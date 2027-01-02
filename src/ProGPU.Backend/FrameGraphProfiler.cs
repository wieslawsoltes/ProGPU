using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace ProGPU.Backend;

/// <summary>
/// Lightweight, cross-platform frame-graph debugger and GPU profiler operating directly
/// over ProGPU's batched <see cref="IWebGpuApi"/> command stream.
/// Captures pass DAG topology, WebGPU hardware timestamp queries, draw/dispatch counts,
/// owned GPU memory budgets, overdraw heatmaps, and deterministic <c>PGFC</c> v1 replays.
/// </summary>
public sealed unsafe class FrameGraphProfiler : IDisposable
{
    private sealed class ActivePassState
    {
        public uint PassIndex;
        public FramePassKind Kind;
        public uint ParentPassIndex;
        public uint DrawCalls;
        public uint DispatchCalls;
        public uint PrimitiveCount;
        public uint BeginTimestampSlot = FrameCaptureArchive.NoTimestampSlot;
        public uint EndTimestampSlot = FrameCaptureArchive.NoTimestampSlot;
        public ulong GpuBeginTicks;
        public ulong GpuEndTicks;
        public ulong GpuDurationNs;
        public ulong CpuEncodeNs;
        public long CpuStartTimestamp;
        public string Label = string.Empty;
    }

    private readonly object _sync = new();
    private readonly List<ActivePassState> _passes = new(64);
    private readonly Dictionary<nuint, ActivePassState> _activeRenderPasses = new();
    private readonly Dictionary<nuint, ActivePassState> _activeComputePasses = new();
    private readonly Dictionary<nuint, ulong> _ownedBuffers = new();
    private readonly Dictionary<nuint, ulong> _ownedTextures = new();
    private readonly List<FrameOverdrawBoxRecord> _overdrawBoxes = new(256);

    private FrameMemoryBudgetPolicy _budgetPolicy;
    private ulong _ownedBufferBytes;
    private ulong _ownedTextureBytes;
    private ulong _peakGpuBytes;
    private ulong _frameStagingUploadBytes;

    private bool _capturingFrame;
    private ulong _frameIndex;
    private uint _viewportWidth;
    private uint _viewportHeight;
    private float _dpiScale = 1.0f;
    private uint _targetFormat;
    private byte[] _commandStream = Array.Empty<byte>();
    private float _timestampPeriodNs = 1.0f;
    private bool _timestampsUsedThisFrame;

    // Optional GPU timestamp query resources owned by this profiler.
    private IWebGpuApi? _queryApiOwner;
    private Device* _queryDevice;
    private QuerySet* _querySet;
    private WgpuBuffer* _resolveBuffer;
    private WgpuBuffer* _readbackBuffer;
    private uint _queryCapacityPasses;
    private uint _timestampPassesAllocated;
    private bool _timestampsResolvedInEncoder;
    private bool _disposed;

    public FrameGraphProfiler(
        uint maxProfiledPasses = 256,
        FrameMemoryBudgetPolicy budgetPolicy = default)
    {
        if (maxProfiledPasses == 0 || maxProfiledPasses > FrameCaptureArchive.MaxPasses)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxProfiledPasses),
                $"Profiled pass capacity must be in [1, {FrameCaptureArchive.MaxPasses}].");
        }
        if (!budgetPolicy.IsValid)
        {
            throw new ArgumentException(
                "Memory budget SuspendTargetBytes cannot exceed MaxGpuBytes.",
                nameof(budgetPolicy));
        }
        MaxProfiledPasses = maxProfiledPasses;
        _budgetPolicy = budgetPolicy;
    }

    public uint MaxProfiledPasses { get; }

    public bool CaptureTimestamps { get; set; } = true;

    public FrameMemoryBudgetPolicy BudgetPolicy
    {
        get { lock (_sync) return _budgetPolicy; }
        set
        {
            if (!value.IsValid)
            {
                throw new ArgumentException(
                    "Memory budget SuspendTargetBytes cannot exceed MaxGpuBytes.",
                    nameof(value));
            }
            lock (_sync) _budgetPolicy = value;
        }
    }

    public bool IsCapturingFrame
    {
        get { lock (_sync) return _capturingFrame; }
    }

    public bool HasHardwareTimestamps => _querySet != null;

    public uint TimestampQuerySlotsUsed
    {
        get { lock (_sync) return _timestampPassesAllocated * 2u; }
    }

    public ulong OwnedBufferBytes
    {
        get { lock (_sync) return _ownedBufferBytes; }
    }

    public ulong OwnedTextureBytes
    {
        get { lock (_sync) return _ownedTextureBytes; }
    }

    public ulong TotalOwnedGpuBytes
    {
        get { lock (_sync) return FrameCaptureArchive.SaturatingAdd(_ownedBufferBytes, _ownedTextureBytes); }
    }

    public ulong PeakGpuBytes
    {
        get { lock (_sync) return _peakGpuBytes; }
    }

    public ulong CurrentFrameStagingUploadBytes
    {
        get { lock (_sync) return _frameStagingUploadBytes; }
    }

    public FrameGraphCapture? LastCapture { get; private set; }

    /// <summary>
    /// Creates an <see cref="IWebGpuApi"/> decorator that intercepts ProGPU's batched WebGPU
    /// command stream directly, automatically injecting timestamp queries and tracking resource budgets.
    /// </summary>
    public FrameCaptureWebGpuApi CreateApiDecorator(
        IWebGpuApi innerApi,
        Device* device,
        bool supportsTimestampQuery,
        float timestampPeriodNs = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(innerApi);
        lock (_sync)
        {
            _timestampPeriodNs = float.IsFinite(timestampPeriodNs) && timestampPeriodNs > 0f
                ? timestampPeriodNs
                : 1.0f;
            if (supportsTimestampQuery && device != null && innerApi is IWebGpuTimestampQueryApi tsApi)
            {
                EnsureTimestampResourcesLocked(innerApi, tsApi, device);
            }
        }
        return new FrameCaptureWebGpuApi(innerApi, this, device);
    }

    /// <summary>
    /// Begins capturing a frame graph over the batched command stream.
    /// </summary>
    public void BeginFrame(
        ulong frameIndex,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale = 1.0f,
        uint targetFormat = 0,
        ReadOnlySpan<byte> commandStream = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_sync)
        {
            _passes.Clear();
            _activeRenderPasses.Clear();
            _activeComputePasses.Clear();
            _overdrawBoxes.Clear();
            _frameIndex = frameIndex;
            _viewportWidth = viewportWidth;
            _viewportHeight = viewportHeight;
            _dpiScale = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1.0f;
            _targetFormat = targetFormat;
            _commandStream = commandStream.IsEmpty ? Array.Empty<byte>() : commandStream.ToArray();
            _frameStagingUploadBytes = 0UL;
            _timestampPassesAllocated = 0u;
            _timestampsUsedThisFrame = false;
            _timestampsResolvedInEncoder = false;
            _capturingFrame = true;
        }
    }

    /// <summary>
    /// Attaches or replaces the immutable batched command stream bytes for the active frame
    /// (for example a compiled <c>PGS1</c> native scene stream or <c>PGPU</c> browser packet).
    /// </summary>
    public void SetCommandStream(ReadOnlySpan<byte> commandStream)
    {
        lock (_sync)
        {
            _commandStream = commandStream.IsEmpty ? Array.Empty<byte>() : commandStream.ToArray();
        }
    }

    /// <summary>
    /// Records one physical-pixel draw bounding box for overdraw heatmap accumulation.
    /// </summary>
    public void RecordDrawOverdrawBox(in FrameOverdrawBoxRecord box)
    {
        lock (_sync)
        {
            if (_capturingFrame)
            {
                _overdrawBoxes.Add(box);
            }
        }
    }

    /// <summary>
    /// Records a batch of draw bounding boxes for overdraw heatmap accumulation.
    /// </summary>
    public void RecordDrawOverdrawBoxes(ReadOnlySpan<FrameOverdrawBoxRecord> boxes)
    {
        lock (_sync)
        {
            if (!_capturingFrame || boxes.IsEmpty)
            {
                return;
            }
            for (int i = 0; i < boxes.Length; i++)
            {
                _overdrawBoxes.Add(boxes[i]);
            }
        }
    }

    /// <summary>
    /// Records a completed pass explicitly (useful for Copy, Present, Overdraw, or deterministic headless replay).
    /// </summary>
    public uint RecordCompletedPass(
        FramePassKind kind,
        string label,
        uint drawCalls = 0,
        uint dispatchCalls = 0,
        uint primitiveCount = 0,
        ulong gpuDurationNs = 0,
        ulong cpuEncodeNs = 0,
        uint parentPassIndex = FrameCaptureArchive.NoParentPass)
    {
        lock (_sync)
        {
            if (!_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return FrameCaptureArchive.NoParentPass;
            }
            uint idx = (uint)_passes.Count;
            _passes.Add(new ActivePassState
            {
                PassIndex = idx,
                Kind = kind,
                ParentPassIndex = parentPassIndex,
                DrawCalls = drawCalls,
                DispatchCalls = dispatchCalls,
                PrimitiveCount = primitiveCount,
                GpuDurationNs = gpuDurationNs,
                CpuEncodeNs = cpuEncodeNs,
                Label = label ?? string.Empty
            });
            return idx;
        }
    }

    /// <summary>
    /// Applies resolved 64-bit WebGPU timestamp query samples to all profiled passes in the current frame.
    /// </summary>
    public void ApplyResolvedTimestamps(ReadOnlySpan<ulong> ticks, float timestampPeriodNs = 0f)
    {
        lock (_sync)
        {
            float period = float.IsFinite(timestampPeriodNs) && timestampPeriodNs > 0f
                ? timestampPeriodNs
                : _timestampPeriodNs;
            if (float.IsFinite(period) && period > 0f)
            {
                _timestampPeriodNs = period;
            }

            for (int i = 0; i < _passes.Count; i++)
            {
                var pass = _passes[i];
                if (pass.BeginTimestampSlot == FrameCaptureArchive.NoTimestampSlot ||
                    pass.EndTimestampSlot == FrameCaptureArchive.NoTimestampSlot)
                {
                    continue;
                }
                if (pass.BeginTimestampSlot < (uint)ticks.Length &&
                    pass.EndTimestampSlot < (uint)ticks.Length)
                {
                    pass.GpuBeginTicks = ticks[(int)pass.BeginTimestampSlot];
                    pass.GpuEndTicks = ticks[(int)pass.EndTimestampSlot];
                    pass.GpuDurationNs = FrameCaptureArchive.ComputeTimestampDurationNs(
                        pass.GpuBeginTicks,
                        pass.GpuEndTicks,
                        _timestampPeriodNs);
                    _timestampsUsedThisFrame = true;
                }
            }
        }
    }

    /// <summary>
    /// Synchronously maps and reads back resolved WebGPU timestamp queries for the completed frame
    /// when hardware timestamp queries were recorded into the readback buffer.
    /// </summary>
    public bool TryReadbackHardwareTimestamps(WgpuContext context, float timestampPeriodNs = 0f)
    {
        ArgumentNullException.ThrowIfNull(context);
        uint slotCount;
        WgpuBuffer* readback;
        IWebGpuApi? api;
        lock (_sync)
        {
            if (!_timestampsResolvedInEncoder || _readbackBuffer == null || _queryApiOwner == null)
            {
                return false;
            }
            slotCount = _timestampPassesAllocated * 2u;
            readback = _readbackBuffer;
            api = _queryApiOwner;
        }

        if (slotCount == 0u || context.IsDisposed || context.IsDeviceLost)
        {
            return false;
        }

        nuint byteSize = (nuint)slotCount * 8u;
        var mapTask = api.BufferMapAsyncTask(readback, MapMode.Read, 0, byteSize);
        context.PollDevice(wait: true);
        if (!mapTask.IsCompletedSuccessfully || mapTask.Result != BufferMapAsyncStatus.Success)
        {
            return false;
        }

        try
        {
            void* ptr = api.BufferGetConstMappedRange(readback, 0, byteSize);
            if (ptr == null)
            {
                return false;
            }
            var ticks = new ReadOnlySpan<ulong>(ptr, (int)slotCount);
            ApplyResolvedTimestamps(ticks, timestampPeriodNs);
            return true;
        }
        finally
        {
            api.BufferUnmap(readback);
        }
    }

    /// <summary>
    /// Finalizes the active frame capture, computes overdraw heatmap & memory budget telemetry,
    /// binds Lean 4 text/geometry proof digests, and returns the immutable <see cref="FrameGraphCapture"/>.
    /// </summary>
    public FrameGraphCapture EndFrame(
        ulong framebufferHash = 0,
        ulong textProofDigest = 0,
        ulong geometryProofDigest = 0,
        uint overdrawWidth = 0,
        uint overdrawHeight = 0,
        ReadOnlySpan<byte> precomputedOverdrawGrid = default)
    {
        lock (_sync)
        {
            _capturingFrame = false;
            uint odW = overdrawWidth > 0 ? overdrawWidth : _viewportWidth;
            uint odH = overdrawHeight > 0 ? overdrawHeight : _viewportHeight;
            byte[] overdrawGrid;
            if (!precomputedOverdrawGrid.IsEmpty)
            {
                overdrawGrid = precomputedOverdrawGrid.ToArray();
            }
            else if (_overdrawBoxes.Count > 0 && odW > 0 && odH > 0)
            {
                overdrawGrid = FrameCaptureArchive.RasterizeOverdrawGrid(
                    odW,
                    odH,
                    CollectionsMarshal.AsSpan(_overdrawBoxes));
            }
            else
            {
                odW = 0;
                odH = 0;
                overdrawGrid = Array.Empty<byte>();
            }

            var passRecords = new FramePassRecord[_passes.Count];
            ulong totalGpuNs = 0;
            for (int i = 0; i < _passes.Count; i++)
            {
                var p = _passes[i];
                totalGpuNs = FrameCaptureArchive.SaturatingAdd(totalGpuNs, p.GpuDurationNs);
                passRecords[i] = new FramePassRecord(
                    p.PassIndex,
                    p.Kind,
                    p.ParentPassIndex,
                    p.DrawCalls,
                    p.DispatchCalls,
                    p.PrimitiveCount,
                    p.BeginTimestampSlot,
                    p.EndTimestampSlot,
                    p.GpuBeginTicks,
                    p.GpuEndTicks,
                    p.GpuDurationNs,
                    p.CpuEncodeNs,
                    p.Label);
            }

            var overdrawStats = FrameCaptureArchive.SummarizeOverdrawGrid(odW, odH, overdrawGrid);
            var memoryRecord = FrameCaptureArchive.EvaluateMemoryBudget(
                _budgetPolicy,
                _ownedBufferBytes,
                _ownedTextureBytes,
                _frameStagingUploadBytes,
                _peakGpuBytes,
                (uint)_ownedBuffers.Count,
                (uint)_ownedTextures.Count,
                totalGpuNs,
                overdrawStats,
                _timestampPeriodNs);

            var flags = FrameCaptureFlags.None;
            if (_timestampsUsedThisFrame) flags |= FrameCaptureFlags.HasTimestampQueries;
            if (overdrawGrid.Length > 0) flags |= FrameCaptureFlags.HasOverdrawHeatmap;
            if (_commandStream.Length > 0) flags |= FrameCaptureFlags.HasCommandStream;
            if (framebufferHash != 0) flags |= FrameCaptureFlags.HasFramebufferHash;
            if (textProofDigest != 0 && geometryProofDigest != 0) flags |= FrameCaptureFlags.HasFormalAttestation;

            var gateFlags = FrameReplayGateFlags.None;
            if (memoryRecord.IsWithinBudget) gateFlags |= FrameReplayGateFlags.MemoryBudgetPassed;
            if (textProofDigest != 0) gateFlags |= FrameReplayGateFlags.TextProofAttested;
            if (geometryProofDigest != 0) gateFlags |= FrameReplayGateFlags.GeometryProofAttested;

            var trailer = new FrameDeterminismTrailer(
                CommandStreamHash: FrameCaptureArchive.ComputeFnv1a64(_commandStream),
                PassGraphHash: FrameCaptureArchive.ComputePassGraphHash(passRecords),
                OverdrawHash: FrameCaptureArchive.ComputeOverdrawHash(odW, odH, overdrawGrid),
                FramebufferHash: framebufferHash,
                TextProofDigest: textProofDigest,
                GeometryProofDigest: geometryProofDigest,
                GateFlags: gateFlags,
                ArchiveChecksum: 0UL);

            var capture = new FrameGraphCapture(
                _frameIndex,
                _viewportWidth,
                _viewportHeight,
                _dpiScale,
                _targetFormat,
                flags,
                passRecords,
                memoryRecord,
                _commandStream,
                odW,
                odH,
                overdrawGrid,
                trailer);

            // Round-trip checksum computation so Trailer.ArchiveChecksum matches Encode(capture).
            byte[] encoded = FrameCaptureArchive.Encode(capture);
            var finalized = FrameCaptureArchive.Decode(encoded);
            LastCapture = finalized;
            return finalized;
        }
    }

    internal void TrackBufferCreated(WgpuBuffer* handle, ulong size)
    {
        if (handle == null) return;
        lock (_sync)
        {
            nuint key = (nuint)handle;
            if (_ownedBuffers.TryGetValue(key, out ulong existing))
            {
                _ownedBufferBytes = _ownedBufferBytes >= existing ? _ownedBufferBytes - existing : 0UL;
            }
            _ownedBuffers[key] = size;
            _ownedBufferBytes = FrameCaptureArchive.SaturatingAdd(_ownedBufferBytes, size);
            UpdatePeakMemoryLocked();
        }
    }

    internal void TrackBufferReleased(WgpuBuffer* handle)
    {
        if (handle == null) return;
        lock (_sync)
        {
            if (_ownedBuffers.Remove((nuint)handle, out ulong existing))
            {
                _ownedBufferBytes = _ownedBufferBytes >= existing ? _ownedBufferBytes - existing : 0UL;
            }
        }
    }

    internal void TrackTextureCreated(Texture* handle, TextureDescriptor* descriptor)
    {
        if (handle == null || descriptor == null) return;
        if (!FrameCaptureArchive.TryComputeLogicalTextureBytes(
                descriptor->Size.Width,
                descriptor->Size.Height,
                Math.Max(1u, descriptor->Size.DepthOrArrayLayers),
                Math.Max(1u, descriptor->MipLevelCount),
                Math.Max(1u, descriptor->SampleCount),
                descriptor->Format,
                descriptor->Dimension,
                out ulong bytes))
        {
            bytes = 0UL;
        }
        lock (_sync)
        {
            nuint key = (nuint)handle;
            if (_ownedTextures.TryGetValue(key, out ulong existing))
            {
                _ownedTextureBytes = _ownedTextureBytes >= existing ? _ownedTextureBytes - existing : 0UL;
            }
            _ownedTextures[key] = bytes;
            _ownedTextureBytes = FrameCaptureArchive.SaturatingAdd(_ownedTextureBytes, bytes);
            UpdatePeakMemoryLocked();
        }
    }

    internal void TrackTextureReleased(Texture* handle)
    {
        if (handle == null) return;
        lock (_sync)
        {
            if (_ownedTextures.Remove((nuint)handle, out ulong existing))
            {
                _ownedTextureBytes = _ownedTextureBytes >= existing ? _ownedTextureBytes - existing : 0UL;
            }
        }
    }

    internal void TrackStagingUpload(ulong bytes)
    {
        if (bytes == 0UL) return;
        lock (_sync)
        {
            if (_capturingFrame)
            {
                _frameStagingUploadBytes = FrameCaptureArchive.SaturatingAdd(_frameStagingUploadBytes, bytes);
            }
        }
    }

    internal bool TryPrepareRenderPassTimestampWrites(
        out RenderPassTimestampWrites writes,
        out uint beginSlot,
        out uint endSlot)
    {
        lock (_sync)
        {
            if (_capturingFrame &&
                CaptureTimestamps &&
                _querySet != null &&
                FrameCaptureArchive.TryAllocateTimestampPair(_timestampPassesAllocated, _queryCapacityPasses, out beginSlot, out endSlot))
            {
                _timestampPassesAllocated++;
                _timestampsUsedThisFrame = true;
                writes = new RenderPassTimestampWrites
                {
                    QuerySet = _querySet,
                    BeginningOfPassWriteIndex = beginSlot,
                    EndOfPassWriteIndex = endSlot
                };
                return true;
            }
        }
        writes = default;
        beginSlot = FrameCaptureArchive.NoTimestampSlot;
        endSlot = FrameCaptureArchive.NoTimestampSlot;
        return false;
    }

    internal bool TryPrepareComputePassTimestampWrites(
        out ComputePassTimestampWrites writes,
        out uint beginSlot,
        out uint endSlot)
    {
        lock (_sync)
        {
            if (_capturingFrame &&
                CaptureTimestamps &&
                _querySet != null &&
                FrameCaptureArchive.TryAllocateTimestampPair(_timestampPassesAllocated, _queryCapacityPasses, out beginSlot, out endSlot))
            {
                _timestampPassesAllocated++;
                _timestampsUsedThisFrame = true;
                writes = new ComputePassTimestampWrites
                {
                    QuerySet = _querySet,
                    BeginningOfPassWriteIndex = beginSlot,
                    EndOfPassWriteIndex = endSlot
                };
                return true;
            }
        }
        writes = default;
        beginSlot = FrameCaptureArchive.NoTimestampSlot;
        endSlot = FrameCaptureArchive.NoTimestampSlot;
        return false;
    }

    internal void OnBeginRenderPass(
        RenderPassEncoder* pass,
        byte* labelPtr,
        uint beginSlot,
        uint endSlot)
    {
        if (pass == null) return;
        string label = ReadUtf8Label(labelPtr, "RenderPass");
        FramePassKind kind = label.Contains("Mask", StringComparison.OrdinalIgnoreCase)
            ? FramePassKind.Mask
            : FramePassKind.Render;
        lock (_sync)
        {
            if (!_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            var state = new ActivePassState
            {
                PassIndex = (uint)_passes.Count,
                Kind = kind,
                ParentPassIndex = FrameCaptureArchive.NoParentPass,
                BeginTimestampSlot = beginSlot,
                EndTimestampSlot = endSlot,
                CpuStartTimestamp = Stopwatch.GetTimestamp(),
                Label = label
            };
            _passes.Add(state);
            _activeRenderPasses[(nuint)pass] = state;
        }
    }

    internal void OnRenderDraw(RenderPassEncoder* pass, uint primitives)
    {
        if (pass == null) return;
        lock (_sync)
        {
            if (_activeRenderPasses.TryGetValue((nuint)pass, out var state))
            {
                state.DrawCalls++;
                state.PrimitiveCount = unchecked(state.PrimitiveCount + primitives);
            }
        }
    }

    internal void OnEndRenderPass(RenderPassEncoder* pass)
    {
        if (pass == null) return;
        long now = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            if (_activeRenderPasses.Remove((nuint)pass, out var state))
            {
                state.CpuEncodeNs = ElapsedNanoseconds(state.CpuStartTimestamp, now);
            }
        }
    }

    internal void OnBeginComputePass(
        ComputePassEncoder* pass,
        byte* labelPtr,
        uint beginSlot,
        uint endSlot)
    {
        if (pass == null) return;
        string label = ReadUtf8Label(labelPtr, "ComputePass");
        FramePassKind kind = label.Contains("Overdraw", StringComparison.OrdinalIgnoreCase)
            ? FramePassKind.Overdraw
            : FramePassKind.Compute;
        lock (_sync)
        {
            if (!_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            var state = new ActivePassState
            {
                PassIndex = (uint)_passes.Count,
                Kind = kind,
                ParentPassIndex = FrameCaptureArchive.NoParentPass,
                BeginTimestampSlot = beginSlot,
                EndTimestampSlot = endSlot,
                CpuStartTimestamp = Stopwatch.GetTimestamp(),
                Label = label
            };
            _passes.Add(state);
            _activeComputePasses[(nuint)pass] = state;
        }
    }

    internal void OnComputeDispatch(ComputePassEncoder* pass, uint workgroups)
    {
        if (pass == null) return;
        lock (_sync)
        {
            if (_activeComputePasses.TryGetValue((nuint)pass, out var state))
            {
                state.DispatchCalls++;
                state.PrimitiveCount = unchecked(state.PrimitiveCount + workgroups);
            }
        }
    }

    internal void OnEndComputePass(ComputePassEncoder* pass)
    {
        if (pass == null) return;
        long now = Stopwatch.GetTimestamp();
        lock (_sync)
        {
            if (_activeComputePasses.Remove((nuint)pass, out var state))
            {
                state.CpuEncodeNs = ElapsedNanoseconds(state.CpuStartTimestamp, now);
            }
        }
    }

    internal void OnCommandCopy(string label, uint itemCount)
    {
        lock (_sync)
        {
            if (!_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            _passes.Add(new ActivePassState
            {
                PassIndex = (uint)_passes.Count,
                Kind = FramePassKind.Copy,
                ParentPassIndex = FrameCaptureArchive.NoParentPass,
                PrimitiveCount = itemCount,
                Label = label
            });
        }
    }

    internal void OnEncoderFinishing(IWebGpuApi innerApi, CommandEncoder* encoder)
    {
        if (encoder == null) return;
        QuerySet* querySet;
        WgpuBuffer* resolveBuf;
        WgpuBuffer* readbackBuf;
        uint queryCount;
        lock (_sync)
        {
            if (!_capturingFrame || _timestampPassesAllocated == 0u || _querySet == null ||
                _resolveBuffer == null || _readbackBuffer == null || _timestampsResolvedInEncoder)
            {
                return;
            }
            querySet = _querySet;
            resolveBuf = _resolveBuffer;
            readbackBuf = _readbackBuffer;
            queryCount = _timestampPassesAllocated * 2u;
            _timestampsResolvedInEncoder = true;
        }

        if (innerApi is IWebGpuTimestampQueryApi tsApi)
        {
            tsApi.CommandEncoderResolveQuerySet(encoder, querySet, 0u, queryCount, resolveBuf, 0UL);
            innerApi.CommandEncoderCopyBufferToBuffer(encoder, resolveBuf, 0UL, readbackBuf, 0UL, (ulong)queryCount * 8UL);
        }
    }

    private void EnsureTimestampResourcesLocked(
        IWebGpuApi innerApi,
        IWebGpuTimestampQueryApi tsApi,
        Device* device)
    {
        if (_querySet != null && _queryDevice == device)
        {
            return;
        }
        ReleaseTimestampResourcesLocked();

        uint slotCount = MaxProfiledPasses * 2u;
        ulong bufferBytes = (ulong)slotCount * 8UL;
        var label = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampQuerySet");
        var qDesc = new QuerySetDescriptor
        {
            Label = (byte*)label,
            Type = QueryType.Timestamp,
            Count = slotCount
        };
        QuerySet* querySet = tsApi.DeviceCreateQuerySet(device, &qDesc);
        SilkMarshal.Free(label);
        if (querySet == null)
        {
            return;
        }

        var resolveLabel = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampResolve");
        var resolveDesc = new BufferDescriptor
        {
            Label = (byte*)resolveLabel,
            Size = bufferBytes,
            Usage = BufferUsage.QueryResolve | BufferUsage.CopySrc,
            MappedAtCreation = false
        };
        WgpuBuffer* resolveBuf = innerApi.DeviceCreateBuffer(device, &resolveDesc);
        SilkMarshal.Free(resolveLabel);

        var readbackLabel = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampReadback");
        var readbackDesc = new BufferDescriptor
        {
            Label = (byte*)readbackLabel,
            Size = bufferBytes,
            Usage = BufferUsage.CopyDst | BufferUsage.MapRead,
            MappedAtCreation = false
        };
        WgpuBuffer* readbackBuf = innerApi.DeviceCreateBuffer(device, &readbackDesc);
        SilkMarshal.Free(readbackLabel);

        if (resolveBuf == null || readbackBuf == null)
        {
            if (resolveBuf != null) innerApi.BufferRelease(resolveBuf);
            if (readbackBuf != null) innerApi.BufferRelease(readbackBuf);
            tsApi.QuerySetDestroy(querySet);
            tsApi.QuerySetRelease(querySet);
            return;
        }

        _queryApiOwner = innerApi;
        _queryDevice = device;
        _querySet = querySet;
        _resolveBuffer = resolveBuf;
        _readbackBuffer = readbackBuf;
        _queryCapacityPasses = MaxProfiledPasses;
    }

    private void ReleaseTimestampResourcesLocked()
    {
        if (_queryApiOwner != null)
        {
            if (_readbackBuffer != null)
            {
                _queryApiOwner.BufferDestroy(_readbackBuffer);
                _queryApiOwner.BufferRelease(_readbackBuffer);
                _readbackBuffer = null;
            }
            if (_resolveBuffer != null)
            {
                _queryApiOwner.BufferDestroy(_resolveBuffer);
                _queryApiOwner.BufferRelease(_resolveBuffer);
                _resolveBuffer = null;
            }
            if (_querySet != null && _queryApiOwner is IWebGpuTimestampQueryApi tsApi)
            {
                tsApi.QuerySetDestroy(_querySet);
                tsApi.QuerySetRelease(_querySet);
                _querySet = null;
            }
        }
        _queryApiOwner = null;
        _queryDevice = null;
        _queryCapacityPasses = 0u;
    }

    private void UpdatePeakMemoryLocked()
    {
        ulong total = FrameCaptureArchive.SaturatingAdd(_ownedBufferBytes, _ownedTextureBytes);
        if (total > _peakGpuBytes)
        {
            _peakGpuBytes = total;
        }
    }

    private static ulong ElapsedNanoseconds(long start, long end)
    {
        if (end <= start) return 0UL;
        double ns = (end - start) * (1_000_000_000.0 / Stopwatch.Frequency);
        return ns <= 0.0 ? 0UL : (ulong)Math.Round(ns, MidpointRounding.AwayFromZero);
    }

    private static string ReadUtf8Label(byte* ptr, string fallback)
    {
        if (ptr == null) return fallback;
        int len = 0;
        while (len < 256 && ptr[len] != 0)
        {
            len++;
        }
        return len == 0 ? fallback : Encoding.UTF8.GetString(ptr, len);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _capturingFrame = false;
            ReleaseTimestampResourcesLocked();
            _passes.Clear();
            _activeRenderPasses.Clear();
            _activeComputePasses.Clear();
            _ownedBuffers.Clear();
            _ownedTextures.Clear();
            _overdrawBoxes.Clear();
        }
    }
}

/// <summary>
/// Zero-copy <see cref="IWebGpuApi"/> decorator that observes ProGPU's batched command stream
/// for <see cref="FrameGraphProfiler"/>, injecting WebGPU pass timestamp writes and tracking
/// GPU buffer/texture/staging memory residency across desktop, Dawn, and browser providers.
/// </summary>
public sealed unsafe class FrameCaptureWebGpuApi :
    IWebGpuApi,
    IWebGpuRenderBundleApi,
    IWebGpuRenderPassExtendedApi,
    IWebGpuTimestampQueryApi,
    IWebGpuTextureLimitsSource
{
    private readonly IWebGpuApi _inner;
    private readonly FrameGraphProfiler _profiler;
    private readonly Device* _device;

    public FrameCaptureWebGpuApi(IWebGpuApi inner, FrameGraphProfiler profiler, Device* device)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));
        _device = device;
    }

    public IWebGpuApi InnerApi => _inner;
    public FrameGraphProfiler Profiler => _profiler;

    public bool TryGetTextureLimits(Device* device, out uint maximumTextureWidth, out uint maximumTextureHeight)
    {
        if (_inner is IWebGpuTextureLimitsSource src)
        {
            return src.TryGetTextureLimits(device, out maximumTextureWidth, out maximumTextureHeight);
        }
        maximumTextureWidth = maximumTextureHeight = 0u;
        return false;
    }

    public BindGroup* DeviceCreateBindGroup(Device* device, BindGroupDescriptor* descriptor) =>
        _inner.DeviceCreateBindGroup(device, descriptor);
    public BindGroupLayout* DeviceCreateBindGroupLayout(Device* device, BindGroupLayoutDescriptor* descriptor) =>
        _inner.DeviceCreateBindGroupLayout(device, descriptor);

    public WgpuBuffer* DeviceCreateBuffer(Device* device, BufferDescriptor* descriptor)
    {
        WgpuBuffer* buf = _inner.DeviceCreateBuffer(device, descriptor);
        if (buf != null && descriptor != null)
        {
            _profiler.TrackBufferCreated(buf, descriptor->Size);
        }
        return buf;
    }

    public CommandEncoder* DeviceCreateCommandEncoder(Device* device, CommandEncoderDescriptor* descriptor) =>
        _inner.DeviceCreateCommandEncoder(device, descriptor);
    public ComputePipeline* DeviceCreateComputePipeline(Device* device, ComputePipelineDescriptor* descriptor) =>
        _inner.DeviceCreateComputePipeline(device, descriptor);
    public PipelineLayout* DeviceCreatePipelineLayout(Device* device, PipelineLayoutDescriptor* descriptor) =>
        _inner.DeviceCreatePipelineLayout(device, descriptor);
    public RenderPipeline* DeviceCreateRenderPipeline(Device* device, RenderPipelineDescriptor* descriptor) =>
        _inner.DeviceCreateRenderPipeline(device, descriptor);
    public Sampler* DeviceCreateSampler(Device* device, SamplerDescriptor* descriptor) =>
        _inner.DeviceCreateSampler(device, descriptor);
    public ShaderModule* DeviceCreateShaderModule(Device* device, ShaderModuleDescriptor* descriptor) =>
        _inner.DeviceCreateShaderModule(device, descriptor);

    public Texture* DeviceCreateTexture(Device* device, TextureDescriptor* descriptor)
    {
        Texture* tex = _inner.DeviceCreateTexture(device, descriptor);
        if (tex != null && descriptor != null)
        {
            _profiler.TrackTextureCreated(tex, descriptor);
        }
        return tex;
    }

    public TextureView* TextureCreateView(Texture* texture, TextureViewDescriptor* descriptor) =>
        _inner.TextureCreateView(texture, descriptor);
    public BindGroupLayout* ComputePipelineGetBindGroupLayout(ComputePipeline* computePipeline, uint groupIndex) =>
        _inner.ComputePipelineGetBindGroupLayout(computePipeline, groupIndex);
    public BindGroupLayout* RenderPipelineGetBindGroupLayout(RenderPipeline* renderPipeline, uint groupIndex) =>
        _inner.RenderPipelineGetBindGroupLayout(renderPipeline, groupIndex);

    public ComputePassEncoder* CommandEncoderBeginComputePass(
        CommandEncoder* commandEncoder,
        ComputePassDescriptor* descriptor)
    {
        uint beginSlot = FrameCaptureArchive.NoTimestampSlot;
        uint endSlot = FrameCaptureArchive.NoTimestampSlot;
        ComputePassEncoder* pass;
        if (descriptor != null && descriptor->TimestampWrites == null &&
            _profiler.TryPrepareComputePassTimestampWrites(out var tsWrites, out beginSlot, out endSlot))
        {
            var localDesc = *descriptor;
            localDesc.TimestampWrites = &tsWrites;
            pass = _inner.CommandEncoderBeginComputePass(commandEncoder, &localDesc);
        }
        else if (descriptor == null &&
            _profiler.TryPrepareComputePassTimestampWrites(out var nullTsWrites, out beginSlot, out endSlot))
        {
            var localDesc = new ComputePassDescriptor { TimestampWrites = &nullTsWrites };
            pass = _inner.CommandEncoderBeginComputePass(commandEncoder, &localDesc);
        }
        else
        {
            pass = _inner.CommandEncoderBeginComputePass(commandEncoder, descriptor);
        }
        _profiler.OnBeginComputePass(pass, descriptor != null ? descriptor->Label : null, beginSlot, endSlot);
        return pass;
    }

    public RenderPassEncoder* CommandEncoderBeginRenderPass(
        CommandEncoder* commandEncoder,
        RenderPassDescriptor* descriptor)
    {
        uint beginSlot = FrameCaptureArchive.NoTimestampSlot;
        uint endSlot = FrameCaptureArchive.NoTimestampSlot;
        RenderPassEncoder* pass;
        if (descriptor != null && descriptor->TimestampWrites == null &&
            _profiler.TryPrepareRenderPassTimestampWrites(out var tsWrites, out beginSlot, out endSlot))
        {
            var localDesc = *descriptor;
            localDesc.TimestampWrites = &tsWrites;
            pass = _inner.CommandEncoderBeginRenderPass(commandEncoder, &localDesc);
        }
        else
        {
            pass = _inner.CommandEncoderBeginRenderPass(commandEncoder, descriptor);
        }
        _profiler.OnBeginRenderPass(pass, descriptor != null ? descriptor->Label : null, beginSlot, endSlot);
        return pass;
    }

    public void CommandEncoderCopyBufferToBuffer(
        CommandEncoder* commandEncoder,
        WgpuBuffer* source,
        ulong sourceOffset,
        WgpuBuffer* destination,
        ulong destinationOffset,
        ulong size)
    {
        _inner.CommandEncoderCopyBufferToBuffer(commandEncoder, source, sourceOffset, destination, destinationOffset, size);
        _profiler.OnCommandCopy("CopyBufferToBuffer", (uint)Math.Min(size, uint.MaxValue));
    }

    public void CommandEncoderCopyBufferToTexture(
        CommandEncoder* commandEncoder,
        ImageCopyBuffer* source,
        ImageCopyTexture* destination,
        Extent3D* copySize)
    {
        _inner.CommandEncoderCopyBufferToTexture(commandEncoder, source, destination, copySize);
        uint pixels = copySize != null ? copySize->Width * copySize->Height : 0u;
        _profiler.OnCommandCopy("CopyBufferToTexture", pixels);
    }

    public void CommandEncoderCopyTextureToBuffer(
        CommandEncoder* commandEncoder,
        ImageCopyTexture* source,
        ImageCopyBuffer* destination,
        Extent3D* copySize)
    {
        _inner.CommandEncoderCopyTextureToBuffer(commandEncoder, source, destination, copySize);
        uint pixels = copySize != null ? copySize->Width * copySize->Height : 0u;
        _profiler.OnCommandCopy("CopyTextureToBuffer", pixels);
    }

    public void CommandEncoderCopyTextureToTexture(
        CommandEncoder* commandEncoder,
        ImageCopyTexture* source,
        ImageCopyTexture* destination,
        Extent3D* copySize)
    {
        _inner.CommandEncoderCopyTextureToTexture(commandEncoder, source, destination, copySize);
        uint pixels = copySize != null ? copySize->Width * copySize->Height : 0u;
        _profiler.OnCommandCopy("CopyTextureToTexture", pixels);
    }

    public CommandBuffer* CommandEncoderFinish(CommandEncoder* commandEncoder, CommandBufferDescriptor* descriptor)
    {
        _profiler.OnEncoderFinishing(_inner, commandEncoder);
        return _inner.CommandEncoderFinish(commandEncoder, descriptor);
    }

    public void ComputePassEncoderSetPipeline(ComputePassEncoder* pass, ComputePipeline* pipeline) =>
        _inner.ComputePassEncoderSetPipeline(pass, pipeline);
    public void ComputePassEncoderSetBindGroup(ComputePassEncoder* pass, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) =>
        _inner.ComputePassEncoderSetBindGroup(pass, groupIndex, group, dynamicOffsetCount, dynamicOffsets);

    public void ComputePassEncoderDispatchWorkgroups(ComputePassEncoder* pass, uint x, uint y, uint z)
    {
        _inner.ComputePassEncoderDispatchWorkgroups(pass, x, y, z);
        ulong wg = (ulong)x * y * z;
        _profiler.OnComputeDispatch(pass, (uint)Math.Min(wg, uint.MaxValue));
    }

    public void ComputePassEncoderDispatchWorkgroupsIndirect(ComputePassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset)
    {
        _inner.ComputePassEncoderDispatchWorkgroupsIndirect(pass, indirectBuffer, indirectOffset);
        _profiler.OnComputeDispatch(pass, 1u);
    }

    public void ComputePassEncoderEnd(ComputePassEncoder* pass)
    {
        _inner.ComputePassEncoderEnd(pass);
        _profiler.OnEndComputePass(pass);
    }

    public void RenderPassEncoderSetPipeline(RenderPassEncoder* pass, RenderPipeline* pipeline) =>
        _inner.RenderPassEncoderSetPipeline(pass, pipeline);
    public void RenderPassEncoderSetBindGroup(RenderPassEncoder* pass, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) =>
        _inner.RenderPassEncoderSetBindGroup(pass, groupIndex, group, dynamicOffsetCount, dynamicOffsets);
    public void RenderPassEncoderSetVertexBuffer(RenderPassEncoder* pass, uint slot, WgpuBuffer* buffer, ulong offset, ulong size) =>
        _inner.RenderPassEncoderSetVertexBuffer(pass, slot, buffer, offset, size);
    public void RenderPassEncoderSetIndexBuffer(RenderPassEncoder* pass, WgpuBuffer* buffer, IndexFormat format, ulong offset, ulong size) =>
        _inner.RenderPassEncoderSetIndexBuffer(pass, buffer, format, offset, size);
    public void RenderPassEncoderSetScissorRect(RenderPassEncoder* pass, uint x, uint y, uint width, uint height) =>
        _inner.RenderPassEncoderSetScissorRect(pass, x, y, width, height);
    public void RenderPassEncoderSetStencilReference(RenderPassEncoder* pass, uint reference) =>
        _inner.RenderPassEncoderSetStencilReference(pass, reference);
    public void RenderPassEncoderSetViewport(RenderPassEncoder* pass, float x, float y, float width, float height, float minDepth, float maxDepth) =>
        _inner.RenderPassEncoderSetViewport(pass, x, y, width, height, minDepth, maxDepth);

    public void RenderPassEncoderDraw(RenderPassEncoder* pass, uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance)
    {
        _inner.RenderPassEncoderDraw(pass, vertexCount, instanceCount, firstVertex, firstInstance);
        ulong prims = (ulong)vertexCount * instanceCount;
        _profiler.OnRenderDraw(pass, (uint)Math.Min(prims, uint.MaxValue));
    }

    public void RenderPassEncoderDrawIndexed(RenderPassEncoder* pass, uint indexCount, uint instanceCount, uint firstIndex, int baseVertex, uint firstInstance)
    {
        _inner.RenderPassEncoderDrawIndexed(pass, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
        ulong prims = (ulong)indexCount * instanceCount;
        _profiler.OnRenderDraw(pass, (uint)Math.Min(prims, uint.MaxValue));
    }

    public void RenderPassEncoderEnd(RenderPassEncoder* pass)
    {
        _inner.RenderPassEncoderEnd(pass);
        _profiler.OnEndRenderPass(pass);
    }

    public void QueueWriteBuffer(Queue* queue, WgpuBuffer* buffer, ulong bufferOffset, void* data, nuint size)
    {
        _inner.QueueWriteBuffer(queue, buffer, bufferOffset, data, size);
        _profiler.TrackStagingUpload(size);
    }

    public void QueueWriteTexture(Queue* queue, ImageCopyTexture* destination, void* data, nuint dataSize, TextureDataLayout* dataLayout, Extent3D* writeSize)
    {
        _inner.QueueWriteTexture(queue, destination, data, dataSize, dataLayout, writeSize);
        _profiler.TrackStagingUpload(dataSize);
    }

    public void QueueSubmit(Queue* queue, nuint commandCount, CommandBuffer** commands) =>
        _inner.QueueSubmit(queue, commandCount, commands);
    public void BufferMapAsync(WgpuBuffer* buffer, MapMode mode, nuint offset, nuint size, PfnBufferMapCallback callback, void* userData) =>
        _inner.BufferMapAsync(buffer, mode, offset, size, callback, userData);
    public Task<BufferMapAsyncStatus> BufferMapAsyncTask(WgpuBuffer* buffer, MapMode mode, nuint offset, nuint size) =>
        _inner.BufferMapAsyncTask(buffer, mode, offset, size);
    public void* BufferGetMappedRange(WgpuBuffer* buffer, nuint offset, nuint size) =>
        _inner.BufferGetMappedRange(buffer, offset, size);
    public void* BufferGetConstMappedRange(WgpuBuffer* buffer, nuint offset, nuint size) =>
        _inner.BufferGetConstMappedRange(buffer, offset, size);
    public void BufferUnmap(WgpuBuffer* buffer) =>
        _inner.BufferUnmap(buffer);

    public void BufferDestroy(WgpuBuffer* buffer)
    {
        _profiler.TrackBufferReleased(buffer);
        _inner.BufferDestroy(buffer);
    }

    public void SurfaceGetCurrentTexture(Surface* surface, SurfaceTexture* surfaceTexture) =>
        _inner.SurfaceGetCurrentTexture(surface, surfaceTexture);
    public void SurfacePresent(Surface* surface) =>
        _inner.SurfacePresent(surface);
    public void SurfaceRelease(Surface* surface) =>
        _inner.SurfaceRelease(surface);
    public void BindGroupRelease(BindGroup* value) =>
        _inner.BindGroupRelease(value);
    public void BindGroupLayoutRelease(BindGroupLayout* value) =>
        _inner.BindGroupLayoutRelease(value);

    public void BufferRelease(WgpuBuffer* value)
    {
        _profiler.TrackBufferReleased(value);
        _inner.BufferRelease(value);
    }

    public void CommandBufferRelease(CommandBuffer* value) => _inner.CommandBufferRelease(value);
    public void CommandEncoderRelease(CommandEncoder* value) => _inner.CommandEncoderRelease(value);
    public void ComputePassEncoderRelease(ComputePassEncoder* value) => _inner.ComputePassEncoderRelease(value);
    public void ComputePipelineRelease(ComputePipeline* value) => _inner.ComputePipelineRelease(value);
    public void PipelineLayoutRelease(PipelineLayout* value) => _inner.PipelineLayoutRelease(value);
    public void RenderPassEncoderRelease(RenderPassEncoder* value) => _inner.RenderPassEncoderRelease(value);
    public void RenderPipelineRelease(RenderPipeline* value) => _inner.RenderPipelineRelease(value);
    public void SamplerRelease(Sampler* value) => _inner.SamplerRelease(value);
    public void ShaderModuleRelease(ShaderModule* value) => _inner.ShaderModuleRelease(value);

    public void TextureDestroy(Texture* value)
    {
        _profiler.TrackTextureReleased(value);
        _inner.TextureDestroy(value);
    }

    public void TextureRelease(Texture* value)
    {
        _profiler.TrackTextureReleased(value);
        _inner.TextureRelease(value);
    }

    public void TextureViewRelease(TextureView* value) => _inner.TextureViewRelease(value);

    public RenderBundleEncoder* DeviceCreateRenderBundleEncoder(Device* device, RenderBundleEncoderDescriptor* descriptor) =>
        ((IWebGpuRenderBundleApi)_inner).DeviceCreateRenderBundleEncoder(device, descriptor);
    public void RenderBundleEncoderSetPipeline(RenderBundleEncoder* encoder, RenderPipeline* pipeline) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderSetPipeline(encoder, pipeline);
    public void RenderBundleEncoderSetBindGroup(RenderBundleEncoder* encoder, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderSetBindGroup(encoder, groupIndex, group, dynamicOffsetCount, dynamicOffsets);
    public void RenderBundleEncoderSetVertexBuffer(RenderBundleEncoder* encoder, uint slot, WgpuBuffer* buffer, ulong offset, ulong size) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderSetVertexBuffer(encoder, slot, buffer, offset, size);
    public void RenderBundleEncoderSetIndexBuffer(RenderBundleEncoder* encoder, WgpuBuffer* buffer, IndexFormat format, ulong offset, ulong size) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderSetIndexBuffer(encoder, buffer, format, offset, size);
    public void RenderBundleEncoderDraw(RenderBundleEncoder* encoder, uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderDraw(encoder, vertexCount, instanceCount, firstVertex, firstInstance);
    public void RenderBundleEncoderDrawIndexed(RenderBundleEncoder* encoder, uint indexCount, uint instanceCount, uint firstIndex, int baseVertex, uint firstInstance) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderDrawIndexed(encoder, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
    public RenderBundle* RenderBundleEncoderFinish(RenderBundleEncoder* encoder, RenderBundleDescriptor* descriptor) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderFinish(encoder, descriptor);
    public void RenderBundleEncoderRelease(RenderBundleEncoder* encoder) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleEncoderRelease(encoder);
    public void RenderPassEncoderExecuteBundles(RenderPassEncoder* pass, nuint bundleCount, RenderBundle** bundles)
    {
        ((IWebGpuRenderBundleApi)_inner).RenderPassEncoderExecuteBundles(pass, bundleCount, bundles);
        _profiler.OnRenderDraw(pass, (uint)Math.Min((ulong)bundleCount, uint.MaxValue));
    }
    public void RenderBundleRelease(RenderBundle* bundle) =>
        ((IWebGpuRenderBundleApi)_inner).RenderBundleRelease(bundle);

    public void RenderPassEncoderSetBlendConstant(RenderPassEncoder* pass, Color* color) =>
        ((IWebGpuRenderPassExtendedApi)_inner).RenderPassEncoderSetBlendConstant(pass, color);
    public void RenderPassEncoderDrawIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset)
    {
        ((IWebGpuRenderPassExtendedApi)_inner).RenderPassEncoderDrawIndirect(pass, indirectBuffer, indirectOffset);
        _profiler.OnRenderDraw(pass, 1u);
    }
    public void RenderPassEncoderDrawIndexedIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset)
    {
        ((IWebGpuRenderPassExtendedApi)_inner).RenderPassEncoderDrawIndexedIndirect(pass, indirectBuffer, indirectOffset);
        _profiler.OnRenderDraw(pass, 1u);
    }

    public QuerySet* DeviceCreateQuerySet(Device* device, QuerySetDescriptor* descriptor) =>
        ((IWebGpuTimestampQueryApi)_inner).DeviceCreateQuerySet(device, descriptor);
    public void CommandEncoderResolveQuerySet(
        CommandEncoder* commandEncoder,
        QuerySet* querySet,
        uint firstQuery,
        uint queryCount,
        WgpuBuffer* destination,
        ulong destinationOffset) =>
        ((IWebGpuTimestampQueryApi)_inner).CommandEncoderResolveQuerySet(
            commandEncoder, querySet, firstQuery, queryCount, destination, destinationOffset);
    public void QuerySetDestroy(QuerySet* querySet) =>
        ((IWebGpuTimestampQueryApi)_inner).QuerySetDestroy(querySet);
    public void QuerySetRelease(QuerySet* querySet) =>
        ((IWebGpuTimestampQueryApi)_inner).QuerySetRelease(querySet);
}
