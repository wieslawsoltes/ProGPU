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
    private readonly Stack<uint> _activePassStack = new();
    private readonly Dictionary<nuint, List<(uint FirstSlot, uint Count)>> _encoderTimestampRanges = new();
    private readonly Dictionary<nuint, ulong> _ownedBuffers = new();
    private readonly Dictionary<nuint, ulong> _ownedTextures = new();
    private readonly List<FrameOverdrawBoxRecord> _overdrawBoxes = new(256);

    private FrameMemoryBudgetPolicy _budgetPolicy;
    private ulong _ownedBufferBytes;
    private ulong _ownedTextureBytes;
    private ulong _peakGpuBytes;
    private ulong _frameStagingUploadBytes;

    private bool _captureTimestamps = true;
    private bool _capturingFrame;
    private ulong _frameIndex;
    private uint _viewportWidth;
    private uint _viewportHeight;
    private float _dpiScale = 1.0f;
    private uint _targetFormat;
    private byte[] _commandStream = Array.Empty<byte>();
    private float _timestampPeriodNs = 1.0f;
    private bool _timestampsUsedThisFrame;
    private FrameGraphCapture? _lastCapture;

    // Optional GPU timestamp query resources owned by this profiler.
    private IWebGpuApi? _queryApiOwner;
    private Device* _queryDevice;
    private QuerySet* _querySet;
    private WgpuBuffer* _resolveBuffer;
    private WgpuBuffer* _readbackBuffer;
    private uint _queryCapacityPasses;
    private uint _timestampPassesAllocated;
    private uint _maxResolvedTimestampSlot;
    private bool _disposed;

    public FrameGraphProfiler(
        uint maxProfiledPasses = 256,
        FrameMemoryBudgetPolicy budgetPolicy = default)
    {
        if (maxProfiledPasses == 0 || maxProfiledPasses > FrameCaptureArchive.MaxTimestampedPasses)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxProfiledPasses),
                $"Profiled pass capacity must be in [1, {FrameCaptureArchive.MaxTimestampedPasses}].");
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

    public bool CaptureTimestamps
    {
        get { lock (_sync) return _captureTimestamps; }
        set { lock (_sync) _captureTimestamps = value; }
    }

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

    public bool HasHardwareTimestamps
    {
        get { lock (_sync) return !_disposed && _querySet != null; }
    }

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

    public FrameGraphCapture? LastCapture
    {
        get { lock (_sync) return _lastCapture; }
    }

    /// <summary>
    /// Creates a capability-preserving <see cref="IWebGpuApi"/> decorator that intercepts
    /// ProGPU's batched WebGPU command stream directly, automatically injecting timestamp
    /// queries and tracking resource budgets while preserving the exact optional interface set
    /// of <paramref name="innerApi"/>.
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
            ObjectDisposedException.ThrowIf(_disposed, this);
            _timestampPeriodNs = float.IsFinite(timestampPeriodNs) && timestampPeriodNs > 0f
                ? timestampPeriodNs
                : 1.0f;
            if (supportsTimestampQuery && device != null && innerApi is IWebGpuTimestampQueryApi tsApi)
            {
                EnsureTimestampResourcesLocked(innerApi, tsApi, device);
            }
            else if (!supportsTimestampQuery || device == null)
            {
                ReleaseTimestampResourcesLocked();
            }
        }
        return FrameCaptureWebGpuApi.Create(innerApi, this);
    }

    /// <summary>
    /// Releases GPU-owned timestamp query resources ahead of <see cref="WgpuContext"/> device
    /// destruction without marking the profiler itself as disposed.
    /// </summary>
    internal void ReleaseGpuResources()
    {
        lock (_sync)
        {
            ReleaseTimestampResourcesLocked();
            _encoderTimestampRanges.Clear();
            _timestampPassesAllocated = 0u;
            _maxResolvedTimestampSlot = 0u;
        }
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
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _passes.Clear();
            _activeRenderPasses.Clear();
            _activeComputePasses.Clear();
            _activePassStack.Clear();
            _encoderTimestampRanges.Clear();
            _overdrawBoxes.Clear();
            _frameIndex = frameIndex;
            _viewportWidth = viewportWidth;
            _viewportHeight = viewportHeight;
            _dpiScale = float.IsFinite(dpiScale) && dpiScale > 0f ? dpiScale : 1.0f;
            _targetFormat = targetFormat;
            _commandStream = commandStream.IsEmpty ? Array.Empty<byte>() : commandStream.ToArray();
            _frameStagingUploadBytes = 0UL;
            _timestampPassesAllocated = 0u;
            _maxResolvedTimestampSlot = 0u;
            _timestampsUsedThisFrame = false;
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
            ObjectDisposedException.ThrowIf(_disposed, this);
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
            if (!_disposed && _capturingFrame)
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
            if (_disposed || !_capturingFrame || boxes.IsEmpty)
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
            if (_disposed || !_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return FrameCaptureArchive.NoParentPass;
            }
            uint idx = (uint)_passes.Count;
            uint normalizedParent = parentPassIndex < idx
                ? parentPassIndex
                : FrameCaptureArchive.NoParentPass;
            FramePassKind normalizedKind = Enum.IsDefined(kind) && (byte)kind >= 1 && (byte)kind <= 6
                ? kind
                : FramePassKind.Render;
            _passes.Add(new ActivePassState
            {
                PassIndex = idx,
                Kind = normalizedKind,
                ParentPassIndex = normalizedParent,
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
            if (_disposed) return;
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
    /// when hardware timestamp queries were resolved into the readback buffer.
    /// Acquires <see cref="WgpuContext.RenderLock"/> before the profiler lock to match disposal lock order.
    /// </summary>
    public bool TryReadbackHardwareTimestamps(WgpuContext context, float timestampPeriodNs = 0f)
    {
        ArgumentNullException.ThrowIfNull(context);
        lock (context.RenderLock)
        {
            if (context.IsDisposed || context.IsDeviceLost || !context.IsInitialized)
            {
                return false;
            }

            uint slotCount;
            WgpuBuffer* readback;
            IWebGpuApi? api;
            lock (_sync)
            {
                if (_disposed ||
                    _maxResolvedTimestampSlot == 0u ||
                    _readbackBuffer == null ||
                    _queryApiOwner == null ||
                    _queryDevice != context.Device)
                {
                    return false;
                }
                slotCount = Math.Min(_maxResolvedTimestampSlot, _queryCapacityPasses * 2u);
                readback = _readbackBuffer;
                api = _queryApiOwner;
            }

            if (slotCount == 0u)
            {
                return false;
            }

            nuint byteSize = (nuint)slotCount * 8u;
            Task<BufferMapAsyncStatus> mapTask = api.BufferMapAsyncTask(readback, MapMode.Read, 0, byteSize);
            if (!mapTask.IsCompleted)
            {
                context.PollDevice(wait: true);
            }

            if (!mapTask.IsCompleted)
            {
                long deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 4); // 250 ms bounded wait
                int spin = 0;
                while (!mapTask.IsCompleted && Stopwatch.GetTimestamp() < deadline && spin < 64)
                {
                    context.PollDevice(wait: false);
                    Thread.Sleep(1);
                    spin++;
                }
            }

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
    }

    /// <summary>
    /// Finalizes the active frame capture, computes overdraw heatmap &amp; memory budget telemetry,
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
            ObjectDisposedException.ThrowIf(_disposed, this);

            uint odW = overdrawWidth > 0 ? overdrawWidth : _viewportWidth;
            uint odH = overdrawHeight > 0 ? overdrawHeight : _viewportHeight;
            if (!precomputedOverdrawGrid.IsEmpty)
            {
                if (odW == 0 || odH == 0 || (ulong)odW * odH != (ulong)precomputedOverdrawGrid.Length)
                {
                    throw new ArgumentException(
                        $"Precomputed overdraw grid length ({precomputedOverdrawGrid.Length}) must match {odW}x{odH}.",
                        nameof(precomputedOverdrawGrid));
                }
            }

            _capturingFrame = false;
            _activeRenderPasses.Clear();
            _activeComputePasses.Clear();
            _activePassStack.Clear();
            _encoderTimestampRanges.Clear();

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

            var finalized = FrameCaptureArchive.FinalizeCapture(capture);
            _lastCapture = finalized;
            return finalized;
        }
    }

    internal void TrackBufferCreated(WgpuBuffer* handle, ulong size)
    {
        if (handle == null) return;
        lock (_sync)
        {
            if (_disposed) return;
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
            if (_disposed) return;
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
            if (!_disposed && _capturingFrame)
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
            if (!_disposed &&
                _capturingFrame &&
                _captureTimestamps &&
                _passes.Count < FrameCaptureArchive.MaxPasses &&
                _querySet != null &&
                FrameCaptureArchive.TryAllocateTimestampPair(_timestampPassesAllocated, _queryCapacityPasses, out beginSlot, out endSlot))
            {
                _timestampPassesAllocated++;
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
            if (!_disposed &&
                _capturingFrame &&
                _captureTimestamps &&
                _passes.Count < FrameCaptureArchive.MaxPasses &&
                _querySet != null &&
                FrameCaptureArchive.TryAllocateTimestampPair(_timestampPassesAllocated, _queryCapacityPasses, out beginSlot, out endSlot))
            {
                _timestampPassesAllocated++;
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

    internal void RollbackUnusedTimestampPair(uint beginSlot, uint endSlot)
    {
        if (beginSlot == FrameCaptureArchive.NoTimestampSlot || endSlot == FrameCaptureArchive.NoTimestampSlot)
        {
            return;
        }
        lock (_sync)
        {
            if (_timestampPassesAllocated > 0u &&
                beginSlot == (_timestampPassesAllocated - 1u) * 2u &&
                endSlot == beginSlot + 1u)
            {
                _timestampPassesAllocated--;
            }
        }
    }

    private void RecordEncoderTimestampRangeLocked(CommandEncoder* encoder, uint beginSlot, uint endSlot)
    {
        if (encoder == null ||
            beginSlot == FrameCaptureArchive.NoTimestampSlot ||
            endSlot == FrameCaptureArchive.NoTimestampSlot ||
            endSlot < beginSlot)
        {
            return;
        }

        uint count = (endSlot - beginSlot) + 1u;
        nuint key = (nuint)encoder;
        if (!_encoderTimestampRanges.TryGetValue(key, out var ranges))
        {
            ranges = new List<(uint FirstSlot, uint Count)>(4);
            _encoderTimestampRanges[key] = ranges;
        }

        if (ranges.Count > 0)
        {
            var last = ranges[^1];
            if (last.FirstSlot + last.Count == beginSlot)
            {
                ranges[^1] = (last.FirstSlot, last.Count + count);
                return;
            }
        }
        ranges.Add((beginSlot, count));
    }

    internal void OnBeginRenderPass(
        CommandEncoder* encoder,
        RenderPassEncoder* pass,
        byte* labelPtr,
        uint beginSlot,
        uint endSlot)
    {
        if (pass == null)
        {
            RollbackUnusedTimestampPair(beginSlot, endSlot);
            return;
        }
        string label = ReadUtf8Label(labelPtr, "RenderPass");
        FramePassKind kind = label.Contains("Mask", StringComparison.OrdinalIgnoreCase)
            ? FramePassKind.Mask
            : FramePassKind.Render;
        lock (_sync)
        {
            if (_disposed || !_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            uint idx = (uint)_passes.Count;
            uint parent = _activePassStack.Count > 0 && _activePassStack.Peek() < idx
                ? _activePassStack.Peek()
                : FrameCaptureArchive.NoParentPass;
            var state = new ActivePassState
            {
                PassIndex = idx,
                Kind = kind,
                ParentPassIndex = parent,
                BeginTimestampSlot = beginSlot,
                EndTimestampSlot = endSlot,
                CpuStartTimestamp = Stopwatch.GetTimestamp(),
                Label = label
            };
            _passes.Add(state);
            _activeRenderPasses[(nuint)pass] = state;
            _activePassStack.Push(idx);
            RecordEncoderTimestampRangeLocked(encoder, beginSlot, endSlot);
        }
    }

    internal void OnRenderDraw(RenderPassEncoder* pass, uint primitives)
    {
        if (pass == null) return;
        lock (_sync)
        {
            if (_activeRenderPasses.TryGetValue((nuint)pass, out var state))
            {
                if (state.DrawCalls < uint.MaxValue)
                {
                    state.DrawCalls++;
                }
                ulong sum = (ulong)state.PrimitiveCount + primitives;
                state.PrimitiveCount = sum >= uint.MaxValue ? uint.MaxValue : (uint)sum;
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
                if (_activePassStack.Count > 0 && _activePassStack.Peek() == state.PassIndex)
                {
                    _activePassStack.Pop();
                }
            }
        }
    }

    internal void OnBeginComputePass(
        CommandEncoder* encoder,
        ComputePassEncoder* pass,
        byte* labelPtr,
        uint beginSlot,
        uint endSlot)
    {
        if (pass == null)
        {
            RollbackUnusedTimestampPair(beginSlot, endSlot);
            return;
        }
        string label = ReadUtf8Label(labelPtr, "ComputePass");
        FramePassKind kind = label.Contains("Overdraw", StringComparison.OrdinalIgnoreCase)
            ? FramePassKind.Overdraw
            : FramePassKind.Compute;
        lock (_sync)
        {
            if (_disposed || !_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            uint idx = (uint)_passes.Count;
            uint parent = _activePassStack.Count > 0 && _activePassStack.Peek() < idx
                ? _activePassStack.Peek()
                : FrameCaptureArchive.NoParentPass;
            var state = new ActivePassState
            {
                PassIndex = idx,
                Kind = kind,
                ParentPassIndex = parent,
                BeginTimestampSlot = beginSlot,
                EndTimestampSlot = endSlot,
                CpuStartTimestamp = Stopwatch.GetTimestamp(),
                Label = label
            };
            _passes.Add(state);
            _activeComputePasses[(nuint)pass] = state;
            _activePassStack.Push(idx);
            RecordEncoderTimestampRangeLocked(encoder, beginSlot, endSlot);
        }
    }

    internal void OnComputeDispatch(ComputePassEncoder* pass, uint workgroups)
    {
        if (pass == null) return;
        lock (_sync)
        {
            if (_activeComputePasses.TryGetValue((nuint)pass, out var state))
            {
                if (state.DispatchCalls < uint.MaxValue)
                {
                    state.DispatchCalls++;
                }
                ulong sum = (ulong)state.PrimitiveCount + workgroups;
                state.PrimitiveCount = sum >= uint.MaxValue ? uint.MaxValue : (uint)sum;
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
                if (_activePassStack.Count > 0 && _activePassStack.Peek() == state.PassIndex)
                {
                    _activePassStack.Pop();
                }
            }
        }
    }

    internal void OnCommandCopy(string label, uint itemCount)
    {
        lock (_sync)
        {
            if (_disposed || !_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            uint idx = (uint)_passes.Count;
            uint parent = _activePassStack.Count > 0 && _activePassStack.Peek() < idx
                ? _activePassStack.Peek()
                : FrameCaptureArchive.NoParentPass;
            _passes.Add(new ActivePassState
            {
                PassIndex = idx,
                Kind = FramePassKind.Copy,
                ParentPassIndex = parent,
                PrimitiveCount = itemCount,
                Label = label
            });
        }
    }

    internal void OnSurfacePresent()
    {
        lock (_sync)
        {
            if (_disposed || !_capturingFrame || _passes.Count >= FrameCaptureArchive.MaxPasses)
            {
                return;
            }
            uint idx = (uint)_passes.Count;
            uint parent = _activePassStack.Count > 0 && _activePassStack.Peek() < idx
                ? _activePassStack.Peek()
                : FrameCaptureArchive.NoParentPass;
            _passes.Add(new ActivePassState
            {
                PassIndex = idx,
                Kind = FramePassKind.Present,
                ParentPassIndex = parent,
                Label = "SurfacePresent"
            });
        }
    }

    internal void OnEncoderFinishing(IWebGpuApi innerApi, CommandEncoder* encoder)
    {
        if (encoder == null) return;
        QuerySet* querySet;
        WgpuBuffer* resolveBuf;
        WgpuBuffer* readbackBuf;
        List<(uint FirstSlot, uint Count)>? ranges;
        lock (_sync)
        {
            if (_disposed ||
                !_capturingFrame ||
                _querySet == null ||
                _resolveBuffer == null ||
                _readbackBuffer == null ||
                !_encoderTimestampRanges.Remove((nuint)encoder, out ranges) ||
                ranges.Count == 0)
            {
                return;
            }
            querySet = _querySet;
            resolveBuf = _resolveBuffer;
            readbackBuf = _readbackBuffer;
            foreach (var (firstSlot, count) in ranges)
            {
                uint endExclusive = firstSlot + count;
                if (endExclusive > _maxResolvedTimestampSlot)
                {
                    _maxResolvedTimestampSlot = endExclusive;
                }
            }
        }

        if (innerApi is IWebGpuTimestampQueryApi tsApi)
        {
            for (int i = 0; i < ranges.Count; i++)
            {
                var (firstSlot, count) = ranges[i];
                if (count == 0u) continue;
                ulong byteOffset = (ulong)firstSlot * 8UL;
                ulong byteSize = (ulong)count * 8UL;
                tsApi.CommandEncoderResolveQuerySet(encoder, querySet, firstSlot, count, resolveBuf, byteOffset);
                innerApi.CommandEncoderCopyBufferToBuffer(encoder, resolveBuf, byteOffset, readbackBuf, byteOffset, byteSize);
            }
        }
    }

    internal void OnEncoderReleased(CommandEncoder* encoder)
    {
        if (encoder == null) return;
        lock (_sync)
        {
            _encoderTimestampRanges.Remove((nuint)encoder);
        }
    }

    private void EnsureTimestampResourcesLocked(
        IWebGpuApi innerApi,
        IWebGpuTimestampQueryApi tsApi,
        Device* device)
    {
        if (_querySet != null && _queryDevice == device && ReferenceEquals(_queryApiOwner, innerApi))
        {
            return;
        }
        ReleaseTimestampResourcesLocked();

        uint slotCount = MaxProfiledPasses * 2u;
        ulong bufferBytes = (ulong)slotCount * 8UL;

        QuerySet* querySet = null;
        nint qLabel = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampQuerySet");
        try
        {
            var qDesc = new QuerySetDescriptor
            {
                Label = (byte*)qLabel,
                Type = QueryType.Timestamp,
                Count = slotCount
            };
            querySet = tsApi.DeviceCreateQuerySet(device, &qDesc);
        }
        finally
        {
            SilkMarshal.Free(qLabel);
        }
        if (querySet == null)
        {
            return;
        }

        WgpuBuffer* resolveBuf = null;
        WgpuBuffer* readbackBuf = null;
        nint resolveLabel = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampResolve");
        try
        {
            var resolveDesc = new BufferDescriptor
            {
                Label = (byte*)resolveLabel,
                Size = bufferBytes,
                Usage = BufferUsage.QueryResolve | BufferUsage.CopySrc,
                MappedAtCreation = false
            };
            resolveBuf = innerApi.DeviceCreateBuffer(device, &resolveDesc);
        }
        finally
        {
            SilkMarshal.Free(resolveLabel);
        }

        nint readbackLabel = SilkMarshal.StringToPtr("ProGPU FrameProfiler TimestampReadback");
        try
        {
            var readbackDesc = new BufferDescriptor
            {
                Label = (byte*)readbackLabel,
                Size = bufferBytes,
                Usage = BufferUsage.CopyDst | BufferUsage.MapRead,
                MappedAtCreation = false
            };
            readbackBuf = innerApi.DeviceCreateBuffer(device, &readbackDesc);
        }
        finally
        {
            SilkMarshal.Free(readbackLabel);
        }

        if (resolveBuf == null || readbackBuf == null)
        {
            if (resolveBuf != null)
            {
                innerApi.BufferDestroy(resolveBuf);
                innerApi.BufferRelease(resolveBuf);
            }
            if (readbackBuf != null)
            {
                innerApi.BufferDestroy(readbackBuf);
                innerApi.BufferRelease(readbackBuf);
            }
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
        if (!double.IsFinite(ns) || ns <= 0.0) return 0UL;
        return ns >= 18446744073709551616.0 ? ulong.MaxValue : (ulong)Math.Floor(ns + 0.5);
    }

    private static string ReadUtf8Label(byte* ptr, string fallback)
    {
        if (ptr == null) return fallback;
        int len = 0;
        while (len < 256 && ptr[len] != 0)
        {
            len++;
        }
        if (len == 0) return fallback;

        // Avoid splitting a multi-byte UTF-8 sequence when truncated at the 256-byte limit.
        if (len == 256 && ptr[256] != 0)
        {
            int back = len;
            while (back > 0 && (ptr[back - 1] & 0xC0) == 0x80)
            {
                back--;
            }
            if (back > 0)
            {
                byte lead = ptr[back - 1];
                int expectedLen = lead < 0x80 ? 1
                    : (lead & 0xE0) == 0xC0 ? 2
                    : (lead & 0xF0) == 0xE0 ? 3
                    : (lead & 0xF8) == 0xF0 ? 4
                    : 1;
                if (len - (back - 1) < expectedLen)
                {
                    len = back - 1;
                }
            }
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
            _activePassStack.Clear();
            _encoderTimestampRanges.Clear();
            _ownedBuffers.Clear();
            _ownedTextures.Clear();
            _overdrawBoxes.Clear();
        }
    }
}

internal unsafe interface IFrameCaptureRenderBundleDecorator : IWebGpuRenderBundleApi
{
    IWebGpuApi InnerApi { get; }
    FrameGraphProfiler Profiler { get; }

    RenderBundleEncoder* IWebGpuRenderBundleApi.DeviceCreateRenderBundleEncoder(Device* device, RenderBundleEncoderDescriptor* descriptor) =>
        ((IWebGpuRenderBundleApi)InnerApi).DeviceCreateRenderBundleEncoder(device, descriptor);
    void IWebGpuRenderBundleApi.RenderBundleEncoderSetPipeline(RenderBundleEncoder* encoder, RenderPipeline* pipeline) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderSetPipeline(encoder, pipeline);
    void IWebGpuRenderBundleApi.RenderBundleEncoderSetBindGroup(RenderBundleEncoder* encoder, uint groupIndex, BindGroup* group, nuint dynamicOffsetCount, uint* dynamicOffsets) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderSetBindGroup(encoder, groupIndex, group, dynamicOffsetCount, dynamicOffsets);
    void IWebGpuRenderBundleApi.RenderBundleEncoderSetVertexBuffer(RenderBundleEncoder* encoder, uint slot, WgpuBuffer* buffer, ulong offset, ulong size) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderSetVertexBuffer(encoder, slot, buffer, offset, size);
    void IWebGpuRenderBundleApi.RenderBundleEncoderSetIndexBuffer(RenderBundleEncoder* encoder, WgpuBuffer* buffer, IndexFormat format, ulong offset, ulong size) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderSetIndexBuffer(encoder, buffer, format, offset, size);
    void IWebGpuRenderBundleApi.RenderBundleEncoderDraw(RenderBundleEncoder* encoder, uint vertexCount, uint instanceCount, uint firstVertex, uint firstInstance) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderDraw(encoder, vertexCount, instanceCount, firstVertex, firstInstance);
    void IWebGpuRenderBundleApi.RenderBundleEncoderDrawIndexed(RenderBundleEncoder* encoder, uint indexCount, uint instanceCount, uint firstIndex, int baseVertex, uint firstInstance) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderDrawIndexed(encoder, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
    RenderBundle* IWebGpuRenderBundleApi.RenderBundleEncoderFinish(RenderBundleEncoder* encoder, RenderBundleDescriptor* descriptor) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderFinish(encoder, descriptor);
    void IWebGpuRenderBundleApi.RenderBundleEncoderRelease(RenderBundleEncoder* encoder) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleEncoderRelease(encoder);
    void IWebGpuRenderBundleApi.RenderPassEncoderExecuteBundles(RenderPassEncoder* pass, nuint bundleCount, RenderBundle** bundles)
    {
        ((IWebGpuRenderBundleApi)InnerApi).RenderPassEncoderExecuteBundles(pass, bundleCount, bundles);
        Profiler.OnRenderDraw(pass, (uint)Math.Min((ulong)bundleCount, uint.MaxValue));
    }
    void IWebGpuRenderBundleApi.RenderBundleRelease(RenderBundle* bundle) =>
        ((IWebGpuRenderBundleApi)InnerApi).RenderBundleRelease(bundle);
}

internal unsafe interface IFrameCaptureRenderPassExtendedDecorator : IWebGpuRenderPassExtendedApi
{
    IWebGpuApi InnerApi { get; }
    FrameGraphProfiler Profiler { get; }

    void IWebGpuRenderPassExtendedApi.RenderPassEncoderSetBlendConstant(RenderPassEncoder* pass, Color* color) =>
        ((IWebGpuRenderPassExtendedApi)InnerApi).RenderPassEncoderSetBlendConstant(pass, color);
    void IWebGpuRenderPassExtendedApi.RenderPassEncoderDrawIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset)
    {
        ((IWebGpuRenderPassExtendedApi)InnerApi).RenderPassEncoderDrawIndirect(pass, indirectBuffer, indirectOffset);
        Profiler.OnRenderDraw(pass, 1u);
    }
    void IWebGpuRenderPassExtendedApi.RenderPassEncoderDrawIndexedIndirect(RenderPassEncoder* pass, WgpuBuffer* indirectBuffer, ulong indirectOffset)
    {
        ((IWebGpuRenderPassExtendedApi)InnerApi).RenderPassEncoderDrawIndexedIndirect(pass, indirectBuffer, indirectOffset);
        Profiler.OnRenderDraw(pass, 1u);
    }
}

internal unsafe interface IFrameCaptureTimestampQueryDecorator : IWebGpuTimestampQueryApi
{
    IWebGpuApi InnerApi { get; }

    QuerySet* IWebGpuTimestampQueryApi.DeviceCreateQuerySet(Device* device, QuerySetDescriptor* descriptor) =>
        ((IWebGpuTimestampQueryApi)InnerApi).DeviceCreateQuerySet(device, descriptor);
    void IWebGpuTimestampQueryApi.CommandEncoderResolveQuerySet(
        CommandEncoder* commandEncoder,
        QuerySet* querySet,
        uint firstQuery,
        uint queryCount,
        WgpuBuffer* destination,
        ulong destinationOffset) =>
        ((IWebGpuTimestampQueryApi)InnerApi).CommandEncoderResolveQuerySet(
            commandEncoder, querySet, firstQuery, queryCount, destination, destinationOffset);
    void IWebGpuTimestampQueryApi.QuerySetDestroy(QuerySet* querySet) =>
        ((IWebGpuTimestampQueryApi)InnerApi).QuerySetDestroy(querySet);
    void IWebGpuTimestampQueryApi.QuerySetRelease(QuerySet* querySet) =>
        ((IWebGpuTimestampQueryApi)InnerApi).QuerySetRelease(querySet);
}

internal unsafe interface IFrameCaptureExternalSurfaceDecorator : IWebGpuExternalSurfaceApi
{
    IWebGpuApi InnerApi { get; }

    void IWebGpuExternalSurfaceApi.ConfigureExternalSurface(Surface* surface, uint width, uint height) =>
        ((IWebGpuExternalSurfaceApi)InnerApi).ConfigureExternalSurface(surface, width, height);
    void IWebGpuExternalSurfaceApi.UnconfigureExternalSurface(Surface* surface) =>
        ((IWebGpuExternalSurfaceApi)InnerApi).UnconfigureExternalSurface(surface);
}

internal unsafe interface IFrameCaptureExternalSurfacePresentationDecorator :
    IFrameCaptureExternalSurfaceDecorator,
    IWebGpuExternalSurfacePresentationApi
{
    PresentMode IWebGpuExternalSurfacePresentationApi.ConfigureExternalSurface(
        Surface* surface,
        uint width,
        uint height,
        bool vsync) =>
        ((IWebGpuExternalSurfacePresentationApi)InnerApi).ConfigureExternalSurface(surface, width, height, vsync);
}

/// <summary>
/// Zero-copy <see cref="IWebGpuApi"/> decorator that observes ProGPU's batched command stream
/// for <see cref="FrameGraphProfiler"/>, injecting WebGPU pass timestamp writes and tracking
/// GPU buffer/texture/staging memory residency across desktop, Dawn, and browser providers
/// while preserving the exact optional capability interface set of the inner API.
/// </summary>
public unsafe class FrameCaptureWebGpuApi :
    IWebGpuApi,
    IWebGpuTextureLimitsSource
{
    private readonly IWebGpuApi _inner;
    private readonly FrameGraphProfiler _profiler;

    public FrameCaptureWebGpuApi(IWebGpuApi inner, FrameGraphProfiler profiler)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _profiler = profiler ?? throw new ArgumentNullException(nameof(profiler));
    }

    public FrameCaptureWebGpuApi(IWebGpuApi inner, FrameGraphProfiler profiler, Device* device)
        : this(inner, profiler)
    {
        _ = device;
    }

    /// <summary>
    /// Creates a capability-preserving decorator exposing the exact subset of optional
    /// <see cref="IWebGpuRenderBundleApi"/>, <see cref="IWebGpuRenderPassExtendedApi"/>,
    /// <see cref="IWebGpuTimestampQueryApi"/>, <see cref="IWebGpuExternalSurfaceApi"/>, and
    /// <see cref="IWebGpuExternalSurfacePresentationApi"/> interfaces implemented by <paramref name="inner"/>.
    /// </summary>
    public static FrameCaptureWebGpuApi Create(IWebGpuApi inner, FrameGraphProfiler profiler)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(profiler);

        bool r = inner is IWebGpuRenderBundleApi;
        bool e = inner is IWebGpuRenderPassExtendedApi;
        bool t = inner is IWebGpuTimestampQueryApi;
        int s = inner is IWebGpuExternalSurfacePresentationApi ? 2
            : inner is IWebGpuExternalSurfaceApi ? 1
            : 0;

        return (r, e, t, s) switch
        {
            (false, false, false, 0) => new FrameCaptureWebGpuApi(inner, profiler),
            (true, false, false, 0) => new Decorator_R(inner, profiler),
            (false, true, false, 0) => new Decorator_E(inner, profiler),
            (true, true, false, 0) => new Decorator_RE(inner, profiler),
            (false, false, true, 0) => new Decorator_T(inner, profiler),
            (true, false, true, 0) => new Decorator_RT(inner, profiler),
            (false, true, true, 0) => new Decorator_ET(inner, profiler),
            (true, true, true, 0) => new Decorator_RET(inner, profiler),

            (false, false, false, 1) => new Decorator_S(inner, profiler),
            (true, false, false, 1) => new Decorator_RS(inner, profiler),
            (false, true, false, 1) => new Decorator_ES(inner, profiler),
            (true, true, false, 1) => new Decorator_RES(inner, profiler),
            (false, false, true, 1) => new Decorator_TS(inner, profiler),
            (true, false, true, 1) => new Decorator_RTS(inner, profiler),
            (false, true, true, 1) => new Decorator_ETS(inner, profiler),
            (true, true, true, 1) => new Decorator_RETS(inner, profiler),

            (false, false, false, 2) => new Decorator_P(inner, profiler),
            (true, false, false, 2) => new Decorator_RP(inner, profiler),
            (false, true, false, 2) => new Decorator_EP(inner, profiler),
            (true, true, false, 2) => new Decorator_REP(inner, profiler),
            (false, false, true, 2) => new Decorator_TP(inner, profiler),
            (true, false, true, 2) => new Decorator_RTP(inner, profiler),
            (false, true, true, 2) => new Decorator_ETP(inner, profiler),
            (true, true, true, 2) => new Decorator_RETP(inner, profiler),
            _ => new FrameCaptureWebGpuApi(inner, profiler)
        };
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
        try
        {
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
        }
        catch
        {
            _profiler.RollbackUnusedTimestampPair(beginSlot, endSlot);
            throw;
        }
        _profiler.OnBeginComputePass(commandEncoder, pass, descriptor != null ? descriptor->Label : null, beginSlot, endSlot);
        return pass;
    }

    public RenderPassEncoder* CommandEncoderBeginRenderPass(
        CommandEncoder* commandEncoder,
        RenderPassDescriptor* descriptor)
    {
        uint beginSlot = FrameCaptureArchive.NoTimestampSlot;
        uint endSlot = FrameCaptureArchive.NoTimestampSlot;
        RenderPassEncoder* pass;
        try
        {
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
        }
        catch
        {
            _profiler.RollbackUnusedTimestampPair(beginSlot, endSlot);
            throw;
        }
        _profiler.OnBeginRenderPass(commandEncoder, pass, descriptor != null ? descriptor->Label : null, beginSlot, endSlot);
        return pass;
    }

    private static uint ComputeCopyVoxelCount(Extent3D* copySize)
    {
        if (copySize == null) return 0u;
        ulong xy = (ulong)copySize->Width * copySize->Height;
        uint depth = Math.Max(1u, copySize->DepthOrArrayLayers);
        if (xy > uint.MaxValue) return uint.MaxValue;
        ulong xyz = xy * depth;
        return xyz >= uint.MaxValue ? uint.MaxValue : (uint)xyz;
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
        _profiler.OnCommandCopy("CopyBufferToTexture", ComputeCopyVoxelCount(copySize));
    }

    public void CommandEncoderCopyTextureToBuffer(
        CommandEncoder* commandEncoder,
        ImageCopyTexture* source,
        ImageCopyBuffer* destination,
        Extent3D* copySize)
    {
        _inner.CommandEncoderCopyTextureToBuffer(commandEncoder, source, destination, copySize);
        _profiler.OnCommandCopy("CopyTextureToBuffer", ComputeCopyVoxelCount(copySize));
    }

    public void CommandEncoderCopyTextureToTexture(
        CommandEncoder* commandEncoder,
        ImageCopyTexture* source,
        ImageCopyTexture* destination,
        Extent3D* copySize)
    {
        _inner.CommandEncoderCopyTextureToTexture(commandEncoder, source, destination, copySize);
        _profiler.OnCommandCopy("CopyTextureToTexture", ComputeCopyVoxelCount(copySize));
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
        ulong xy = (ulong)x * y;
        uint clamped = xy >= uint.MaxValue
            ? (z == 0u ? 0u : uint.MaxValue)
            : (uint)Math.Min(xy * z, uint.MaxValue);
        _profiler.OnComputeDispatch(pass, clamped);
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

    public void SurfacePresent(Surface* surface)
    {
        _inner.SurfacePresent(surface);
        _profiler.OnSurfacePresent();
    }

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

    public void CommandEncoderRelease(CommandEncoder* value)
    {
        _profiler.OnEncoderReleased(value);
        _inner.CommandEncoderRelease(value);
    }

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

    private sealed class Decorator_R(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator;
    private sealed class Decorator_E(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator;
    private sealed class Decorator_RE(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator;
    private sealed class Decorator_T(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureTimestampQueryDecorator;
    private sealed class Decorator_RT(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureTimestampQueryDecorator;
    private sealed class Decorator_ET(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator;
    private sealed class Decorator_RET(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator;

    private sealed class Decorator_S(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_RS(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_ES(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_RES(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_TS(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_RTS(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_ETS(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfaceDecorator;
    private sealed class Decorator_RETS(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfaceDecorator;

    private sealed class Decorator_P(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_RP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_EP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_REP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_TP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_RTP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_ETP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
    private sealed class Decorator_RETP(IWebGpuApi inner, FrameGraphProfiler profiler) : FrameCaptureWebGpuApi(inner, profiler), IFrameCaptureRenderBundleDecorator, IFrameCaptureRenderPassExtendedDecorator, IFrameCaptureTimestampQueryDecorator, IFrameCaptureExternalSurfacePresentationDecorator;
}
