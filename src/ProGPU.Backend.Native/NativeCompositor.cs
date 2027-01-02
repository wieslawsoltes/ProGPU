using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Silk.NET.WebGPU;

namespace ProGPU.Backend.Native;

/// <summary>
/// Owns one ProGPU C++ renderer over an existing typed WebGPU device.
/// </summary>
/// <remarks>
/// Each typed family render crosses the C ABI once and submits one native
/// WebGPU command buffer. Semantic scene rendering also crosses once and
/// shares one encoder across distinct retained buffer domains. Reusing a domain
/// flushes the current graph before its payload can be overwritten. The compositor is
/// owner-thread affine and must be disposed before its
/// <see cref="WgpuContext"/> unless context disposal does so first.
/// The public constructor selects the directly linked wgpu-native module;
/// <see cref="NativeDawnAdapter"/> creates the provider-resolved Dawn variant.
/// </remarks>
public sealed unsafe class NativeCompositor : IDisposable
{
    private const uint ExternalImageSourceViewFlag = 1U;
    private const uint SceneFramePreserveTargetFlag = 1U << 0;
    private const uint SceneFrameDamageRectFlag = 1U << 1;

    private readonly WgpuContext _context;
    private readonly TextureFormat _targetFormat;
    private readonly NativeRendererInteropKind _interopKind;
    private readonly NativeEngineOptionsFlags _engineOptionsFlags;
    private static long s_nextHitTestOwner;
    private readonly long _hitTestOwner = AllocateHitTestOwner();
    private ulong _installedSceneId;
    private ulong _installedSceneGeneration;
    private nint _engine;
    private int _disposeState;
    private NativeMethods.SceneBand[]? _pooledNativeBands;
    private System.Buffers.MemoryHandle[]? _pooledBandHandles;

    /// <summary>Resolved occupied-page sampling policy, independent of ordinary image sampling.</summary>
    public GpuTilePageSamplingPath TilePageSamplingPath =>
        GpuImageSamplingPolicy.ResolveTilePagePath(_context.ImageSamplingPreference);

    public NativeCompositor(
        WgpuContext context,
        TextureFormat targetFormat)
        : this(context, targetFormat, NativeEngineOptionsFlags.None)
    {
    }

    public NativeCompositor(
        WgpuContext context,
        TextureFormat targetFormat,
        NativeEngineOptionsFlags engineOptionsFlags)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsDisposed || !context.IsInitialized)
        {
            throw new ObjectDisposedException(nameof(context));
        }
        if (context.BackendKind != WgpuBackendKind.SilkNative)
        {
            throw new NotSupportedException(
                "This native binary accepts only the exact Silk.NET 2.23 wgpu-native ABI. Dawn and browser devices require their own adapters.");
        }

        var nativeFormat = ToNativeFormat(targetFormat);
        var options = new NativeMethods.EngineOptions
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.EngineOptions>(),
            AbiVersion = NativeMethods.AbiVersion,
            BackendAbi = NativeMethods.WgpuNativeMay2024BackendAbi,
            TargetFormat = nativeFormat,
            Device = (nuint)context.Device,
            Queue = (nuint)context.Queue,
            Flags = GetEngineFlags(context) | (ulong)engineOptionsFlags
        };

        lock (context.RenderLock)
        {
            var engine = nint.Zero;
            var status = NativeMethods.Create(&options, &engine);
            if (status != NativeRendererStatus.Success || engine == 0)
            {
                throw new NativeRendererException(
                    status,
                    "The ProGPU native renderer could not be created.");
            }
            _engine = engine;
        }

        _context = context;
        _targetFormat = targetFormat;
        _interopKind = NativeRendererInteropKind.WgpuNative;
        _engineOptionsFlags = engineOptionsFlags;
        WgpuContext.Disposing += OnContextDisposing;
    }

    private NativeCompositor(
        WgpuContext context,
        TextureFormat targetFormat,
        nint engine,
        NativeRendererInteropKind interopKind)
    {
        _context = context;
        _targetFormat = targetFormat;
        _engine = engine;
        _interopKind = interopKind;
        WgpuContext.Disposing += OnContextDisposing;
    }

    internal static NativeCompositor CreateDawn(
        WgpuContext context,
        TextureFormat targetFormat,
        nuint instance,
        nuint device,
        nuint queue,
        nint resolverContext,
        nint resolveProc)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsDisposed || !context.IsInitialized)
        {
            throw new ObjectDisposedException(nameof(context));
        }
        if (context.BackendKind != WgpuBackendKind.DawnNative)
        {
            throw new NotSupportedException(
                "The provider-resolved native renderer requires an exact Dawn context.");
        }
        if (instance == 0 || device == 0 || queue == 0 ||
            resolverContext == 0 || resolveProc == 0)
        {
            throw new ArgumentException(
                "Dawn instance, device, queue, and procedure resolver handles are required.");
        }

        var options = CreateDawnOptions(
            context,
            targetFormat,
            instance,
            device,
            queue,
            resolverContext,
            resolveProc);
        nint engine = 0;
        lock (context.RenderLock)
        {
            NativeRendererStatus status =
                NativeDawnMethods.Create(&options, &engine);
            if (status != NativeRendererStatus.Success || engine == 0)
            {
                throw new NativeRendererException(
                    status,
                    "The provider-resolved ProGPU native renderer could not be created.");
            }
        }
        return new NativeCompositor(
            context,
            targetFormat,
            engine,
            NativeRendererInteropKind.Dawn);
    }

    public bool IsDisposed => Volatile.Read(ref _disposeState) != 0;

    /// <summary>
    /// Creates a replacement native compositor on a newly initialized WebGPU
    /// context after device loss, preserving the latest immutable semantic
    /// scene snapshot without carrying any old-device GPU handle across.
    /// </summary>
    /// <remarks>
    /// The source remains terminal and caller-owned. Dispose it only after
    /// this transactional operation succeeds. The replacement's first frame
    /// rebuilds device resources; stable replay performs no payload upload.
    /// </remarks>
    public NativeCompositor Recreate(WgpuContext replacementContext)
    {
        ArgumentNullException.ThrowIfNull(replacementContext);
        if (!_context.IsDeviceLost)
        {
            throw new InvalidOperationException(
                "A native compositor can be recreated only after its WebGPU context reports device loss.");
        }
        if (ReferenceEquals(replacementContext, _context) ||
            replacementContext.IsDisposed ||
            !replacementContext.IsInitialized ||
            replacementContext.IsDeviceLost)
        {
            throw new ArgumentException(
                "The replacement must be a live, newly initialized WebGPU context.",
                nameof(replacementContext));
        }
        if (_interopKind != NativeRendererInteropKind.WgpuNative ||
            replacementContext.BackendKind != WgpuBackendKind.SilkNative)
        {
            throw new NotSupportedException(
                "Use NativeDawnAdapter.RecreateCompositor for a Dawn renderer; this overload accepts only the exact Silk.NET 2.23 wgpu-native ABI.");
        }

        var options = new NativeMethods.EngineOptions
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.EngineOptions>(),
            AbiVersion = NativeMethods.AbiVersion,
            BackendAbi = NativeMethods.WgpuNativeMay2024BackendAbi,
            TargetFormat = ToNativeFormat(_targetFormat),
            Device = (nuint)replacementContext.Device,
            Queue = (nuint)replacementContext.Queue,
            Flags = GetEngineFlags(replacementContext) | (ulong)_engineOptionsFlags
        };

        nint replacement = 0;
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.MarkDeviceLost(
                _interopKind, _engine));
            lock (replacementContext.RenderLock)
            {
                var status = NativeMethods.Recreate(
                    _engine,
                    &options,
                    &replacement);
                if (status != NativeRendererStatus.Success || replacement == 0)
                {
                    throw new NativeRendererException(
                        status,
                        ReadLastError());
                }
            }
        }
        return new NativeCompositor(
            replacementContext,
            _targetFormat,
            replacement,
            NativeRendererInteropKind.WgpuNative);
    }

    internal NativeCompositor RecreateDawn(
        WgpuContext replacementContext,
        nuint instance,
        nuint device,
        nuint queue,
        nint resolverContext,
        nint resolveProc)
    {
        ArgumentNullException.ThrowIfNull(replacementContext);
        if (_interopKind != NativeRendererInteropKind.Dawn ||
            !_context.IsDeviceLost)
        {
            throw new InvalidOperationException(
                "A Dawn compositor can be recreated only after its Dawn context reports device loss.");
        }
        if (ReferenceEquals(replacementContext, _context) ||
            replacementContext.IsDisposed ||
            !replacementContext.IsInitialized ||
            replacementContext.IsDeviceLost ||
            replacementContext.BackendKind != WgpuBackendKind.DawnNative)
        {
            throw new ArgumentException(
                "The replacement must be a live, newly initialized Dawn context.",
                nameof(replacementContext));
        }

        var options = CreateDawnOptions(
            replacementContext,
            _targetFormat,
            instance,
            device,
            queue,
            resolverContext,
            resolveProc);
        nint replacement = 0;
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeDawnMethods.MarkDeviceLost(_engine));
            lock (replacementContext.RenderLock)
            {
                NativeRendererStatus status = NativeDawnMethods.Recreate(
                    _engine,
                    &options,
                    &replacement);
                if (status != NativeRendererStatus.Success || replacement == 0)
                {
                    throw new NativeRendererException(
                        status,
                        ReadLastError());
                }
            }
        }
        return new NativeCompositor(
            replacementContext,
            _targetFormat,
            replacement,
            NativeRendererInteropKind.Dawn);
    }

    /// <summary>
    /// Returns the queue token for the most recently submitted native frame.
    /// </summary>
    public NativeSubmissionToken GetLastSubmissionToken()
    {
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ulong value = 0;
            ThrowForStatus(NativeRendererInterop.GetLastSubmission(
                _interopKind, _engine, &value));
            return new NativeSubmissionToken(value, _engine);
        }
    }

    /// <summary>
    /// Enumerates unique buffers and textures directly retained by this native
    /// engine, including pending submission leases. This is logical resource
    /// storage, not driver residency or total device usage. Does not submit,
    /// wait, purge or read back pixels. Call at an owner-thread API boundary.
    /// </summary>
    public NativeGpuMemorySnapshot GetGpuMemorySnapshot()
    {
        var snapshot = new NativeGpuMemorySnapshot { StructSize = (uint)Unsafe.SizeOf<NativeGpuMemorySnapshot>() };
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.GetGpuMemorySnapshot(_interopKind, _engine, &snapshot));
        }
        return snapshot;
    }

    /// <summary>
    /// Reads actual initialized-device cache-raster limits on the renderer owner
    /// thread. Does not submit, allocate a texture, infer primary DPI or use an
    /// adapter/default limit when the device query is unavailable.
    /// </summary>
    public NativeCacheRasterLimits GetCacheRasterLimits()
    {
        var limits = new NativeCacheRasterLimits
        {
            StructSize = (uint)Unsafe.SizeOf<NativeCacheRasterLimits>(),
            Version = 1,
        };
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.GetCacheRasterLimits(_interopKind, _engine, &limits));
        }

        return limits;
    }

    /// <summary>Starts asynchronous worker-thread shader/pipeline prewarm for the engine's device.</summary>
    public void Prewarm()
    {
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.Prewarm(_interopKind, _engine));
        }
    }

    /// <summary>Polls non-blocking worker prewarm progress for the engine's device.</summary>
    public NativePrewarmStatus GetPrewarmStatus()
    {
        var status = new NativePrewarmStatus { StructSize = (uint)Unsafe.SizeOf<NativePrewarmStatus>() };
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.GetPrewarmStatus(_interopKind, _engine, &status));
        }
        return status;
    }

    /// <summary>Waits until any active worker prewarm finishes and returns its final status.</summary>
    public NativePrewarmStatus WaitPrewarm()
    {
        var status = new NativePrewarmStatus { StructSize = (uint)Unsafe.SizeOf<NativePrewarmStatus>() };
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.WaitPrewarm(_interopKind, _engine));
            ThrowForStatus(NativeRendererInterop.GetPrewarmStatus(_interopKind, _engine, &status));
        }
        return status;
    }

    /// <summary>Reads host-readable per-frame and cumulative engine counters without resetting them.</summary>
    public NativeFrameCounters ReadFrameCounters()
    {
        var counters = new NativeFrameCounters { StructSize = (uint)Unsafe.SizeOf<NativeFrameCounters>() };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.ReadFrameCounters(_interopKind, _engine, &counters));
        }
        return counters;
    }

    /// <summary>Takes and resets page-upload shift telemetry since the previous call.</summary>
    public NativeUploadCounters TakeUploadCounters()
    {
        var counters = new NativeUploadCounters { StructSize = (uint)Unsafe.SizeOf<NativeUploadCounters>() };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.TakeUploadCounters(_interopKind, _engine, &counters));
        }
        return counters;
    }

    /// <summary>Reads per-owner GPU and CPU memory breakdown across all 20 native owners.</summary>
    public NativeMemoryCensus GetMemoryCensus()
    {
        var census = new NativeMemoryCensus
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMemoryCensus>(),
            OwnerCount = NativeMemoryCensus.OwnerCapacity
        };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.GetMemoryCensus(_interopKind, _engine, &census));
        }
        return census;
    }

    /// <summary>Releases retained scene snapshots, staging vectors, and per-scene buffers while keeping pipelines and atlases warm.</summary>
    public void TrimMemory()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.TrimMemory(_interopKind, _engine));
        }
    }

    /// <summary>Configures deterministic frame capture, GPU timestamp profiling, overdraw heatmaps, and memory/overdraw budgets.</summary>
    public void SetFrameCaptureOptions(NativeFrameCaptureOptions options)
    {
        var raw = new NativeMethods.FrameCaptureOptions
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.FrameCaptureOptions>(),
            Flags = (uint)options.Flags,
            MaxProfiledPasses = options.MaxProfiledPasses,
            MaxOverdrawDepth = options.MaxOverdrawDepth,
            MaxMeanOverdrawMilli = options.MaxMeanOverdrawMilli,
            Reserved0 = 0,
            MaxGpuBytes = options.MaxGpuBytes,
            MaxStagingBytes = options.MaxStagingBytes,
            SuspendTargetBytes = options.SuspendTargetBytes,
            MaxFrameGpuDurationNs = options.MaxFrameGpuDurationNs,
            TextProofDigest = options.TextProofDigest,
            GeometryProofDigest = options.GeometryProofDigest
        };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.SetFrameCaptureOptions(_interopKind, _engine, &raw));
        }
    }

    /// <summary>Reads summary telemetry for the most recently captured frame.</summary>
    public NativeFrameCaptureSummary GetFrameCaptureSummary()
    {
        var raw = new NativeMethods.FrameCaptureSummary
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.FrameCaptureSummary>()
        };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.GetFrameCaptureSummary(_interopKind, _engine, &raw));
        }
        return ToFrameCaptureSummary(raw);
    }

    /// <summary>Exports the most recently captured frame as a canonical <c>PGFC</c> v1 binary archive.</summary>
    public byte[] ExportFrameCapture()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            nuint required = 0;
            ThrowForStatus(NativeRendererInterop.ExportFrameCapture(_interopKind, _engine, null, 0, &required));
            if (required == 0)
            {
                return [];
            }

            var buffer = new byte[checked((int)required)];
            nuint written = 0;
            fixed (byte* pDest = buffer)
            {
                ThrowForStatus(NativeRendererInterop.ExportFrameCapture(
                    _interopKind, _engine, pDest, (nuint)buffer.Length, &written));
            }
            if ((int)written != buffer.Length)
            {
                Array.Resize(ref buffer, checked((int)written));
            }
            return buffer;
        }
    }

    /// <summary>Verifies the most recently captured frame against a baseline <c>PGFC</c> v1 archive.</summary>
    public NativeFrameCaptureReplayResult VerifyFrameCaptureReplay(
        ReadOnlySpan<byte> baselinePgfc,
        bool requireFormalAttestation = false)
    {
        if (baselinePgfc.IsEmpty)
        {
            throw new ArgumentException("Baseline PGFC archive cannot be empty.", nameof(baselinePgfc));
        }
        uint gateFlags = 0;
        uint budgetViolations = 0;
        NativeRendererStatus status;
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            fixed (byte* pBaseline = baselinePgfc)
            {
                status = NativeRendererInterop.VerifyFrameCaptureReplay(
                    _interopKind,
                    _engine,
                    pBaseline,
                    (nuint)baselinePgfc.Length,
                    requireFormalAttestation ? 1U : 0U,
                    &gateFlags,
                    &budgetViolations);
            }
            if (status != NativeRendererStatus.Success && status != NativeRendererStatus.InternalError)
            {
                ThrowForStatus(status);
            }
        }
        return new NativeFrameCaptureReplayResult(
            status == NativeRendererStatus.Success,
            gateFlags,
            budgetViolations);
    }

    /// <summary>Replays the embedded <c>PGS1</c> stream inside <paramref name="baselinePgfc"/> onto <paramref name="target"/> and verifies deterministic replay parity.</summary>
    public NativeFrameCaptureReplayResult ReplayFrameCapture(
        GpuTexture target,
        ReadOnlySpan<byte> baselinePgfc,
        float dpiScale = 1f,
        Vector4? clearColor = null,
        bool preserveTarget = false,
        bool requireFormalAttestation = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (baselinePgfc.IsEmpty)
        {
            throw new ArgumentException("Baseline PGFC archive cannot be empty.", nameof(baselinePgfc));
        }
        var frame = BuildSceneFrame(target, dpiScale, clearColor ?? default, preserveTarget, null);
        var rawSummary = new NativeMethods.FrameCaptureSummary
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.FrameCaptureSummary>()
        };
        uint gateFlags = 0;
        uint budgetViolations = 0;
        NativeRendererStatus status;
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            fixed (byte* pBaseline = baselinePgfc)
            {
                status = NativeRendererInterop.ReplayFrameCapture(
                    _interopKind,
                    _engine,
                    &frame,
                    pBaseline,
                    (nuint)baselinePgfc.Length,
                    requireFormalAttestation ? 1U : 0U,
                    &gateFlags,
                    &budgetViolations,
                    &rawSummary);
            }
            if (status != NativeRendererStatus.Success && status != NativeRendererStatus.InternalError)
            {
                ThrowForStatus(status);
            }
        }
        target.NotifyExternalContentChanged();
        return new NativeFrameCaptureReplayResult(
            status == NativeRendererStatus.Success,
            gateFlags,
            budgetViolations,
            ToFrameCaptureSummary(rawSummary));
    }

    /// <summary>Exports the most recently captured frame as Chrome Trace Event JSON.</summary>
    public string ExportFrameCaptureChromeTrace()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            nuint required = 0;
            ThrowForStatus(NativeRendererInterop.ExportFrameCaptureChromeTrace(
                _interopKind, _engine, null, 0, &required));
            if (required == 0)
            {
                return string.Empty;
            }
            var buffer = new byte[checked((int)required)];
            nuint written = 0;
            fixed (byte* pDest = buffer)
            {
                ThrowForStatus(NativeRendererInterop.ExportFrameCaptureChromeTrace(
                    _interopKind, _engine, pDest, (nuint)buffer.Length, &written));
            }
            return System.Text.Encoding.UTF8.GetString(buffer, 0, checked((int)written));
        }
    }

    /// <summary>Exports the colorized RGBA8 overdraw heatmap image for the most recently captured frame.</summary>
    public NativeOverdrawRgba8Image ExportFrameCaptureOverdrawRgba8()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            uint width = 0;
            uint height = 0;
            nuint required = 0;
            ThrowForStatus(NativeRendererInterop.ExportFrameCaptureOverdrawRgba8(
                _interopKind, _engine, null, 0, &width, &height, &required));
            if (required == 0)
            {
                return new NativeOverdrawRgba8Image(0, 0, []);
            }
            var buffer = new byte[checked((int)required)];
            nuint written = 0;
            fixed (byte* pDest = buffer)
            {
                ThrowForStatus(NativeRendererInterop.ExportFrameCaptureOverdrawRgba8(
                    _interopKind, _engine, pDest, (nuint)buffer.Length, &width, &height, &written));
            }
            if ((int)written != buffer.Length)
            {
                Array.Resize(ref buffer, checked((int)written));
            }
            return new NativeOverdrawRgba8Image(width, height, buffer);
        }
    }

    private static NativeFrameCaptureSummary ToFrameCaptureSummary(in NativeMethods.FrameCaptureSummary raw) =>
        new(
            raw.Flags,
            raw.FrameIndex,
            raw.ViewportWidth,
            raw.ViewportHeight,
            raw.PassCount,
            raw.BudgetFlags,
            raw.UtilizationBps,
            raw.MaxOverdraw,
            raw.MeanOverdrawMilli,
            raw.GateFlags,
            raw.TotalGpuDurationNs,
            raw.TotalCpuEncodeNs,
            raw.OwnedGpuBytes,
            raw.ArchiveByteSize,
            raw.CommandStreamHash,
            raw.PassGraphHash,
            raw.OverdrawHash,
            raw.FramebufferHash,
            raw.TextProofDigest,
            raw.GeometryProofDigest,
            raw.ArchiveChecksum);

    /// <summary>Transfers native engine owner-thread affinity to the calling thread.</summary>
    public void AdoptOwnerThread()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.AdoptOwnerThread(_interopKind, _engine));
        }
    }

    /// <summary>Schedules a one-shot texture-to-texture copy on the next render command encoder.</summary>
    public void SetPresentCopy(GpuTexture source, GpuTexture destination)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.SetPresentCopy(
                _interopKind, _engine, (nuint)source.TexturePtr, (nuint)destination.TexturePtr));
        }
    }

    /// <summary>Configures the parked-scene byte budget for multi-target scene retention.</summary>
    public void SetSceneBudget(ulong budgetBytes)
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.SetSceneBudget(_interopKind, _engine, budgetBytes));
        }
    }

    /// <summary>Evicts a parked non-active scene by ID.</summary>
    public void ReleaseScene(ulong sceneId)
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.ReleaseScene(_interopKind, _engine, sceneId));
        }
    }

    /// <summary>Queries parked scene count, retained bytes, and active budget.</summary>
    public NativeSceneStoreMetrics GetSceneStoreMetrics()
    {
        var metrics = new NativeSceneStoreMetrics { StructSize = (uint)Unsafe.SizeOf<NativeSceneStoreMetrics>() };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.GetSceneStoreMetrics(_interopKind, _engine, &metrics));
        }
        return metrics;
    }

    /// <summary>Registers reusable vector glyph outlines by key for <see cref="NativeSceneRecordFlags.GlyphOutlineKeys"/> frames.</summary>
    public void RegisterGlyphOutlines(
        ReadOnlySpan<NativeRegisteredGlyphOutline> outlines,
        ReadOnlySpan<NativePathSegment> segments)
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            fixed (NativeRegisteredGlyphOutline* pOutlines = outlines)
            fixed (NativePathSegment* pSegments = segments)
            {
                ThrowForStatus(NativeRendererInterop.RegisterGlyphOutlines(
                    _interopKind,
                    _engine,
                    pOutlines,
                    (nuint)outlines.Length,
                    pSegments,
                    (nuint)segments.Length));
            }
        }
    }

    /// <summary>Releases all registered glyph outlines associated with <paramref name="faceId"/>.</summary>
    public void ReleaseGlyphFace(ulong faceId)
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.ReleaseGlyphFace(_interopKind, _engine, faceId));
        }
    }

    /// <summary>Reads metadata about recorded and loaded pipeline prewarm keys.</summary>
    public NativePipelineRecordInfo GetPipelineRecordInfo()
    {
        var info = new NativePipelineRecordInfo { StructSize = (uint)Unsafe.SizeOf<NativePipelineRecordInfo>() };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.GetPipelineRecordInfo(_interopKind, _engine, &info));
        }
        return info;
    }

    /// <summary>Serializes the engine's warm pipeline-key manifest for startup prewarm persistence.</summary>
    public byte[] WritePipelineRecord()
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            nuint required = 0;
            var probeStatus = NativeRendererInterop.WritePipelineRecord(_interopKind, _engine, null, 0, &required);
            if (probeStatus != NativeRendererStatus.Success && probeStatus != NativeRendererStatus.InvalidArgument)
            {
                ThrowForStatus(probeStatus);
            }
            if (required == 0)
            {
                return Array.Empty<byte>();
            }
            byte[] buffer = new byte[checked((int)required)];
            fixed (byte* pBuffer = buffer)
            {
                nuint written = 0;
                ThrowForStatus(NativeRendererInterop.WritePipelineRecord(
                    _interopKind, _engine, pBuffer, (nuint)buffer.Length, &written));
                if ((int)written < buffer.Length)
                {
                    Array.Resize(ref buffer, (int)written);
                }
            }
            return buffer;
        }
    }

    /// <summary>Loads a previously recorded pipeline-key manifest for subsequent <see cref="Prewarm"/> calls.</summary>
    public void ReadPipelineRecord(ReadOnlySpan<byte> bytes)
    {
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            fixed (byte* pBytes = bytes)
            {
                ThrowForStatus(NativeRendererInterop.ReadPipelineRecord(
                    _interopKind, _engine, pBytes, (nuint)bytes.Length));
            }
        }
    }

    /// <summary>Applies a byte-range delta against the currently retained scene generation.</summary>
    public NativeSceneUpdateMetrics UpdateSceneDelta(
        ulong sceneId,
        ulong baseGeneration,
        ulong streamSize,
        ReadOnlySpan<NativeSceneDeltaRange> ranges,
        ReadOnlySpan<byte> patchedBytes)
    {
        var metrics = new NativeMethods.SceneMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>() };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            fixed (NativeSceneDeltaRange* pRanges = ranges)
            fixed (byte* pBytes = patchedBytes)
            {
                var delta = new NativeSceneDelta
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeSceneDelta>(),
                    RangeCount = checked((uint)ranges.Length),
                    SceneId = sceneId,
                    BaseGeneration = baseGeneration,
                    StreamSize = streamSize,
                    Ranges = (nuint)pRanges,
                    Bytes = (nuint)pBytes,
                    ByteCount = (ulong)patchedBytes.Length
                };
                ThrowForStatus(NativeRendererInterop.UpdateSceneDelta(_interopKind, _engine, &delta, &metrics));
                _installedSceneId = metrics.SceneId;
                _installedSceneGeneration = metrics.Generation;
            }
        }
        return ToSceneMetrics(metrics);
    }

    /// <summary>
    /// Installs and renders a retained semantic scene stream in a single C ABI crossing
    /// (<c>progpu_native_engine_submit_scene_stream</c>).
    /// </summary>
    public NativeSceneFrameMetrics SubmitSceneStream(
        GpuTexture target,
        float dpiScale,
        Vector4 clearColor,
        ReadOnlySpan<byte> stream,
        out NativeSceneUpdateMetrics sceneMetrics,
        bool preserveTarget = false,
        NativeSceneDamageRect? damage = null)
    {
        ValidateTarget(target);
        var localSceneMetrics = new NativeMethods.SceneMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>() };
        var frameMetrics = new NativeMethods.SceneFrameMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>() };
        var frame = BuildSceneFrame(target, dpiScale, clearColor, preserveTarget, damage);
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            fixed (byte* pStream = stream)
            {
                ThrowForStatus(NativeRendererInterop.SubmitSceneStream(
                    _interopKind,
                    _engine,
                    &frame,
                    pStream,
                    (nuint)stream.Length,
                    &localSceneMetrics,
                    &frameMetrics));
                _installedSceneId = localSceneMetrics.SceneId;
                _installedSceneGeneration = localSceneMetrics.Generation;
            }
        }
        target.NotifyExternalContentChanged();
        sceneMetrics = ToSceneMetrics(localSceneMetrics);
        return ToSceneFrameMetrics(in frameMetrics);
    }

    /// <summary>
    /// Renders a caller-owned scene stream directly without copying or retaining its bytes inside the engine
    /// (<c>progpu_native_engine_render_scene_borrowed</c>).
    /// </summary>
    public NativeSceneFrameMetrics RenderSceneBorrowed(
        GpuTexture target,
        float dpiScale,
        Vector4 clearColor,
        ReadOnlySpan<byte> stream,
        out NativeSceneUpdateMetrics sceneMetrics,
        bool preserveTarget = false,
        NativeSceneDamageRect? damage = null,
        bool bandPreculled = false)
    {
        ValidateTarget(target);
        if (bandPreculled && !damage.HasValue)
        {
            throw new ArgumentException("BandPreculled requires a damage rectangle.", nameof(bandPreculled));
        }
        var localSceneMetrics = new NativeMethods.SceneMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>() };
        var frameMetrics = new NativeMethods.SceneFrameMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>() };
        var frame = BuildSceneFrame(target, dpiScale, clearColor, preserveTarget, damage, bandPreculled);
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            fixed (byte* pStream = stream)
            {
                ThrowForStatus(NativeRendererInterop.RenderSceneBorrowed(
                    _interopKind,
                    _engine,
                    &frame,
                    pStream,
                    (nuint)stream.Length,
                    &localSceneMetrics,
                    &frameMetrics));
            }
        }
        target.NotifyExternalContentChanged();
        sceneMetrics = ToSceneMetrics(localSceneMetrics);
        return ToSceneFrameMetrics(in frameMetrics);
    }

    /// <summary>
    /// Renders a scene stream stored in a pre-pinned <see cref="NativeSharedCommandRing"/>
    /// across the C-ABI boundary in a single raw-pointer FFI call with zero per-frame
    /// <c>GCHandle</c> pinning or byte copies.
    /// </summary>
    public NativeSceneFrameMetrics RenderScenePinnedRing(
        GpuTexture target,
        float dpiScale,
        Vector4 clearColor,
        NativeSharedCommandRing ring,
        int streamLength,
        out NativeSceneUpdateMetrics sceneMetrics,
        bool preserveTarget = false,
        NativeSceneDamageRect? damage = null,
        bool bandPreculled = false)
    {
        ArgumentNullException.ThrowIfNull(ring);
        if (streamLength <= 0 || streamLength > ring.CapacityBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(streamLength));
        }
        ValidateTarget(target);
        if (bandPreculled && !damage.HasValue)
        {
            throw new ArgumentException("BandPreculled requires a damage rectangle.", nameof(bandPreculled));
        }
        var localSceneMetrics = new NativeMethods.SceneMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>() };
        var frameMetrics = new NativeMethods.SceneFrameMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>() };
        var frame = BuildSceneFrame(target, dpiScale, clearColor, preserveTarget, damage, bandPreculled);
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            ThrowForStatus(NativeRendererInterop.RenderSceneBorrowed(
                _interopKind,
                _engine,
                &frame,
                ring.PinnedPointer,
                (nuint)streamLength,
                &localSceneMetrics,
                &frameMetrics));
        }
        GC.KeepAlive(ring);
        target.NotifyExternalContentChanged();
        sceneMetrics = ToSceneMetrics(localSceneMetrics);
        return ToSceneFrameMetrics(in frameMetrics);
    }

    /// <summary>
    /// Renders an array of caller-owned pre-culled horizontal band streams into <paramref name="target"/>
    /// using exact hardware band damage scissors (<c>progpu_native_engine_render_scene_bands_borrowed</c>).
    /// </summary>
    public NativeSceneFrameMetrics RenderSceneBandsBorrowed(
        GpuTexture target,
        float dpiScale,
        Vector4 clearColor,
        ReadOnlySpan<NativeRecordedBand> bands,
        out NativeSceneUpdateMetrics sceneMetrics,
        bool preserveTarget = true)
    {
        ValidateTarget(target);
        var localSceneMetrics = new NativeMethods.SceneMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>() };
        var frameMetrics = new NativeMethods.SceneFrameMetrics { StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>() };
        var frame = BuildSceneFrame(target, dpiScale, clearColor, preserveTarget, damage: null, bandPreculled: false);
        if (bands.IsEmpty)
        {
            sceneMetrics = ToSceneMetrics(localSceneMetrics);
            return ToSceneFrameMetrics(in frameMetrics);
        }

        var count = bands.Length;
        if (_pooledNativeBands == null || _pooledNativeBands.Length < count)
        {
            _pooledNativeBands = new NativeMethods.SceneBand[count];
            _pooledBandHandles = new System.Buffers.MemoryHandle[count];
        }
        var nativeBands = _pooledNativeBands;
        var handles = _pooledBandHandles!;
        int pinnedCount = 0;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var band = bands[i];
                if (band.Y0 >= band.Y1 || band.Y1 > target.Height || band.Stream.IsEmpty)
                {
                    throw new ArgumentOutOfRangeException(nameof(bands), "Band row range or stream is invalid.");
                }
                handles[i] = band.Stream.Pin();
                pinnedCount = i + 1;
                nativeBands[i] = new NativeMethods.SceneBand
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneBand>(),
                    Flags = 0U,
                    Y0 = band.Y0,
                    Y1 = band.Y1,
                    Stream = handles[i].Pointer,
                    StreamSize = (nuint)band.Stream.Length,
                    SceneId = band.SceneId,
                    Generation = band.Generation
                };
            }

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                fixed (NativeMethods.SceneBand* pBands = nativeBands)
                {
                    ThrowForStatus(NativeRendererInterop.RenderSceneBandsBorrowed(
                        _interopKind,
                        _engine,
                        &frame,
                        pBands,
                        (nuint)count,
                        &localSceneMetrics,
                        &frameMetrics));
                }
            }
        }
        finally
        {
            for (var i = 0; i < pinnedCount; i++)
            {
                handles[i].Dispose();
                handles[i] = default;
            }
        }

        target.NotifyExternalContentChanged();
        sceneMetrics = ToSceneMetrics(localSceneMetrics);
        return ToSceneFrameMetrics(in frameMetrics);
    }

    private static NativeMethods.SceneFrame BuildSceneFrame(
        GpuTexture target,
        float dpiScale,
        Vector4 clearColor,
        bool preserveTarget,
        NativeSceneDamageRect? damage,
        bool bandPreculled = false)
    {
        if (bandPreculled && !damage.HasValue)
        {
            throw new ArgumentException("BandPreculled requires a damage rectangle.", nameof(bandPreculled));
        }
        if (damage is { } value &&
            (!float.IsFinite(value.X) || !float.IsFinite(value.Y) ||
             !float.IsFinite(value.Width) || !float.IsFinite(value.Height) ||
             value.Width <= 0f || value.Height <= 0f))
        {
            throw new ArgumentOutOfRangeException(nameof(damage));
        }
        return new NativeMethods.SceneFrame
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrame>(),
            Width = target.Width,
            Height = target.Height,
            DpiScale = dpiScale,
            TargetView = (nuint)target.ViewPtr,
            ClearColor = new NativeMethods.NativeColor
            {
                R = clearColor.X,
                G = clearColor.Y,
                B = clearColor.Z,
                A = clearColor.W
            },
            Flags = (preserveTarget ? SceneFramePreserveTargetFlag : 0U) |
                (damage.HasValue ? SceneFrameDamageRectFlag : 0U) |
                (bandPreculled ? (uint)NativeMethods.SceneFrameBandPreculledFlag : 0U),
            DamageX = damage?.X ?? 0f,
            DamageY = damage?.Y ?? 0f,
            DamageWidth = damage?.Width ?? 0f,
            DamageHeight = damage?.Height ?? 0f
        };
    }

    private static NativeSceneFrameMetrics ToSceneFrameMetrics(in NativeMethods.SceneFrameMetrics metrics) =>
        new(
            metrics.CommandCount,
            metrics.DrawCallCount,
            metrics.FamilySwitchCount,
            metrics.SubmissionCount,
            metrics.VertexUploadBytes,
            metrics.IndexUploadBytes,
            metrics.TextureUploadBytes,
            metrics.UniformUploadBytes,
            metrics.CoverageStagingBytes,
            metrics.PayloadHash,
            metrics.BrushUploadBytes,
            metrics.GradientStopUploadBytes,
            metrics.TextStyleUploadBytes,
            metrics.ColorGlyphUploadBytes)
        {
            CpuPreflightNanoseconds = metrics.CpuPreflightNanoseconds,
            CpuResourceNanoseconds = metrics.CpuResourceNanoseconds,
            CpuEncodeNanoseconds = metrics.CpuEncodeNanoseconds,
            CpuFlushNanoseconds = metrics.CpuFlushNanoseconds,
            CpuFinalizeNanoseconds = metrics.CpuFinalizeNanoseconds,
            CpuTotalNanoseconds = metrics.CpuTotalNanoseconds,
        };

    /// <summary>
    /// Returns pooled group-layer activity for the most recently submitted frame.
    /// </summary>
    public NativeLayerMetrics GetLayerMetrics()
    {
        var metrics = new NativeMethods.LayerMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.LayerMetrics>()
        };
        lock (_context.RenderLock)
        {
            ThrowIfDisposed();
            ThrowForStatus(NativeRendererInterop.GetLayerMetrics(
                _interopKind, _engine, &metrics));
        }
        return new NativeLayerMetrics(
            metrics.TextureWidth,
            metrics.TextureHeight,
            metrics.TextureGeneration,
            metrics.AllocationCount,
            metrics.ContentPassCount,
            metrics.CompositePassCount,
            metrics.CacheHit != 0U,
            metrics.TextureBytes,
            metrics.VertexUploadBytes,
            metrics.UniformUploadBytes,
            metrics.MaskKind,
            metrics.MaskRevision,
            metrics.MaskBindGroupGeneration,
            metrics.MaskBindGroupCacheHit != 0U,
            metrics.MaskUniformUploadBytes,
            metrics.ClipPathCount,
            metrics.ClipRasterizedPathCount,
            metrics.ClipPassCount,
            metrics.ClipCacheHit != 0U,
            metrics.ClipPathUploadBytes,
            metrics.ClipCoverageStagingBytes,
            metrics.ClipTextureBytes,
            metrics.EffectKind,
            metrics.EffectRevision,
            metrics.EffectPassCount,
            metrics.EffectCacheHit != 0U,
            metrics.EffectUniformUploadBytes,
            metrics.EffectTextureBytes,
            metrics.EffectCount,
            metrics.EffectChainRevision,
            metrics.EffectTextureGeneration,
            metrics.EffectAllocationCount,
            metrics.BlendMode,
            metrics.BlendSourcePassCount,
            metrics.BlendPipelineCacheHit != 0U,
            metrics.BlendSourceTextureGeneration,
            metrics.BlendSourceAllocationCount,
            metrics.BlendSourceTextureBytes);
    }

    /// <summary>
    /// Tests whether the GPU has completed a native submission without waiting.
    /// </summary>
    public bool IsSubmissionComplete(NativeSubmissionToken token) =>
        PollSubmission(token, wait: false);

    /// <summary>
    /// Waits until the GPU completes a native submission.
    /// </summary>
    public void WaitForSubmission(NativeSubmissionToken token)
    {
        if (!PollSubmission(token, wait: true))
        {
            throw new NativeRendererException(
                NativeRendererStatus.DeviceLost,
                "The WebGPU queue did not complete the requested native submission.");
        }
    }

    public static NativeRendererInfo GetInfo()
    {
        if (NativeMethods.GetAbiVersion() != NativeMethods.AbiVersion)
        {
            throw new NotSupportedException(
                "The loaded ProGPU native renderer has an incompatible ABI.");
        }

        var info = new NativeMethods.EngineInfo
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.EngineInfo>()
        };
        if (NativeMethods.GetInfo(&info) == 0)
        {
            throw new InvalidOperationException(
                "The ProGPU native renderer did not return its capability record.");
        }

        byte* namePointer = info.Name;
        var name = Marshal.PtrToStringUTF8((nint)namePointer) ?? string.Empty;
        return new NativeRendererInfo(
            info.AbiVersion,
            info.BackendAbi,
            (NativeRendererCapabilities)info.Capabilities,
            name);
    }

    /// <summary>
    /// Transactionally replaces the same-device texture-view table used by
    /// external image resources in retained pointer-free scenes.
    /// </summary>
    public void BindSceneExternalImages(
        ReadOnlySpan<NativeSceneExternalImageBinding> bindings)
    {
        if ((uint)bindings.Length > NativeMethods.SceneMaximumResources)
        {
            throw new ArgumentOutOfRangeException(nameof(bindings));
        }

        NativeMethods.SceneExternalImageBinding[]? rented = null;
        Span<NativeMethods.SceneExternalImageBinding> nativeBindings =
            bindings.Length <= 64
                ? stackalloc NativeMethods.SceneExternalImageBinding[
                    bindings.Length]
                : (rented = ArrayPool<NativeMethods.SceneExternalImageBinding>
                    .Shared.Rent(bindings.Length)).AsSpan(0, bindings.Length);
        try
        {
            ulong previousResourceId = 0U;
            NativeSceneExternalImageRole previousRole =
                NativeSceneExternalImageRole.Primary;
            for (int index = 0; index < bindings.Length; index++)
            {
                ref readonly NativeSceneExternalImageBinding binding =
                    ref bindings[index];
                if (binding.ResourceId == 0U ||
                    binding.Generation == 0U ||
                    (uint)binding.Role >
                        (uint)NativeSceneExternalImageRole.Mask ||
                    (binding.ResourceId < previousResourceId ||
                        binding.ResourceId == previousResourceId &&
                        binding.Role <= previousRole))
                {
                    throw new ArgumentException(
                        "External scene image bindings must have nonzero generations and strictly increasing resource/role keys.",
                        nameof(bindings));
                }
                ValidateSceneExternalImageSource(
                    binding.Texture,
                    binding.Role);
                previousResourceId = binding.ResourceId;
                previousRole = binding.Role;
                nativeBindings[index] = new NativeMethods.SceneExternalImageBinding
                {
                    StructSize = (uint)Unsafe.SizeOf<
                        NativeMethods.SceneExternalImageBinding>(),
                    Flags = (uint)binding.Role,
                    ResourceId = binding.ResourceId,
                    Generation = binding.Generation,
                    TextureView = (nuint)binding.Texture.ViewPtr,
                    Width = binding.Texture.Width,
                    Height = binding.Texture.Height
                };
            }

            fixed (NativeMethods.SceneExternalImageBinding* bindingPointer =
                nativeBindings)
            {
                lock (_context.RenderLock)
                {
                    ThrowIfDisposed();
                    ThrowForStatus(
                        NativeRendererInterop.BindSceneExternalImages(
                            _interopKind,
                            _engine,
                            bindingPointer,
                            (nuint)bindings.Length));
                }
            }
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<NativeMethods.SceneExternalImageBinding>.Shared.Return(
                    rented);
            }
        }
    }

    /// <summary>
    /// Validates and transactionally installs one immutable semantic scene
    /// snapshot. The native engine copies a changed generation and retains an
    /// identical generation without copying it again.
    /// </summary>
    public NativeSceneUpdateMetrics UpdateScene(ReadOnlySpan<byte> stream)
    {
        if (stream.IsEmpty)
        {
            throw new ArgumentException(
                "A semantic scene stream cannot be empty.",
                nameof(stream));
        }
        var metrics = new NativeMethods.SceneMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>()
        };
        fixed (byte* streamPointer = stream)
        {
            lock (_context.RenderLock)
            {
                ThrowIfDisposed();
                ThrowForStatus(NativeRendererInterop.UpdateScene(
                    _interopKind,
                    _engine,
                    streamPointer,
                    (nuint)stream.Length,
                    &metrics));
                _installedSceneId = metrics.SceneId;
                _installedSceneGeneration = metrics.Generation;
            }
        }
        return ToSceneMetrics(metrics);
    }

    /// <summary>
    /// Begins one asynchronous GPU query against the hit-test index carried by
    /// the installed immutable semantic scene. Stable queries reuse all native
    /// scene buffers and cross the managed/native boundary once.
    /// </summary>
    public NativeGpuHitTestRequestToken BeginGpuHitTest(
        in NativeGpuHitTestQuery query)
        => BeginGpuHitTestCore(query, 0, 0);

    /// <summary>
    /// Starts a query only if the requested immutable scene is still installed.
    /// The identity check and native submission share the render lock. Use this
    /// overload with an owner map retained for that exact scene generation.
    /// </summary>
    public NativeGpuHitTestRequestToken BeginGpuHitTest(
        in NativeGpuHitTestQuery query, ulong sceneId, ulong generation)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sceneId);
        ArgumentOutOfRangeException.ThrowIfZero(generation);
        return BeginGpuHitTestCore(query, sceneId, generation);
    }

    private NativeGpuHitTestRequestToken BeginGpuHitTestCore(
        in NativeGpuHitTestQuery query, ulong sceneId, ulong generation)
    {
        var nativeQuery = query;
        ulong token = 0;
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            if (sceneId != 0 &&
                (sceneId != _installedSceneId || generation != _installedSceneGeneration))
            {
                throw new InvalidOperationException(
                    "The hit-test owner snapshot is not the installed native scene generation.");
            }
            ThrowForStatus(NativeRendererInterop.BeginHitTest(
                _interopKind,
                _engine,
                &nativeQuery,
                &token));
            return new NativeGpuHitTestRequestToken(
                token, _hitTestOwner, _installedSceneId, _installedSceneGeneration);
        }
    }

    internal NativeGpuHitTestIndexInfo GetGpuHitTestIndexInfo(ulong sceneId, ulong generation)
    {
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            if (sceneId != _installedSceneId || generation != _installedSceneGeneration)
                throw new InvalidOperationException(
                    "Hit-test diagnostics require the installed native scene generation.");
            NativeSceneHitTestIndex index = default;
            byte hasIndex = 0, uploaded = 0;
            ThrowForStatus(NativeRendererInterop.GetHitTestIndex(
                _interopKind, _engine, &index, &hasIndex, &uploaded));
            return new(hasIndex != 0, uploaded != 0, index.PrimitiveCount,
                index.NodeCount, index.PrimitiveIndexCount, index.PathSegmentCount);
        }
    }

    private static long AllocateHitTestOwner()
    {
        long identity = Interlocked.Increment(ref s_nextHitTestOwner);
        if (identity <= 0)
            throw new InvalidOperationException("The native hit-test compositor identity space was exhausted.");
        return identity;
    }

    /// <summary>
    /// Binds copied source owners to the currently installed scene without GPU
    /// work. Querying remains unsupported until that scene carries a native index.
    /// </summary>
    public NativeGpuHitTestOwnerSnapshot<TOwner> BindGpuHitTestOwners<TOwner>(
        NativeGpuHitTestOwnerMap<TOwner> owners, ulong sceneId, ulong generation)
        where TOwner : class
    {
        ArgumentNullException.ThrowIfNull(owners);
        ArgumentOutOfRangeException.ThrowIfZero(sceneId);
        ArgumentOutOfRangeException.ThrowIfZero(generation);
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            if (sceneId != _installedSceneId || generation != _installedSceneGeneration)
                throw new InvalidOperationException(
                    "Source owners must be bound to the installed native scene generation.");
            return new(this, _hitTestOwner, owners, sceneId, generation);
        }
    }

    /// <summary>
    /// Polls a GPU hit-test readback without blocking. The supplied span must
    /// cover the result capacity encoded in the originating query, or be empty
    /// to explicitly discard the ordered list while retaining the summary.
    /// In list mode, <paramref name="summary"/>'s Hit field is the total hit
    /// count and its remaining diagnostic fields describe traversal. In
    /// zero-list mode it contains the topmost hit instead.
    /// </summary>
    public bool TryPollGpuHitTest(
        NativeGpuHitTestRequestToken token,
        Span<NativeGpuHitTestResult> results,
        out int resultCount,
        out NativeGpuHitTestResult summary)
        => ReadGpuHitTest(token, results, out resultCount, out summary, wait: false);

    /// <summary>
    /// Completes a previously submitted query on the desktop owner thread.
    /// Waits on the native map callback without managed spinning or application
    /// event pumping. Result order, summary and empty-span discard semantics
    /// match <see cref="TryPollGpuHitTest"/>. Browser callers must use polling.
    /// If the provider cannot complete its wait, retain the token to poll later
    /// or dispose the compositor; a terminal map failure retires the request.
    /// </summary>
    public int WaitGpuHitTest(
        NativeGpuHitTestRequestToken token,
        Span<NativeGpuHitTestResult> results,
        out NativeGpuHitTestResult summary)
    {
        ReadGpuHitTest(token, results, out int resultCount, out summary, wait: true);
        return resultCount;
    }

    private bool ReadGpuHitTest(
        NativeGpuHitTestRequestToken token,
        Span<NativeGpuHitTestResult> results,
        out int resultCount,
        out NativeGpuHitTestResult summary,
        bool wait)
    {
        if (!token.IsValid || token.Owner != _hitTestOwner)
        {
            throw new ArgumentException(
                "The GPU hit-test token belongs to another native compositor.",
                nameof(token));
        }
        if (results.Length > NativeGpuHitTestQuery.MaximumResultCount)
        {
            throw new ArgumentOutOfRangeException(nameof(results));
        }

        uint nativeResultCount = 0;
        byte complete = 0;
        NativeGpuHitTestResult nativeSummary = default;
        fixed (NativeGpuHitTestResult* resultPointer = results)
        {
            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                if (wait)
                {
                    ThrowForStatus(NativeRendererInterop.WaitHitTest(
                        _interopKind, _engine, token.Value, resultPointer,
                        (uint)results.Length, &nativeResultCount, &nativeSummary));
                    complete = 1;
                }
                else
                {
                    ThrowForStatus(NativeRendererInterop.PollHitTest(
                        _interopKind,
                        _engine,
                        token.Value,
                        resultPointer,
                        (uint)results.Length,
                        &nativeResultCount,
                        &nativeSummary,
                        &complete));
                }
            }
        }
        resultCount = checked((int)nativeResultCount);
        summary = nativeSummary;
        return complete != 0;
    }

    /// <summary>
    /// Renders the installed immutable semantic scene generation in display
    /// list order to one target.
    /// </summary>
    public NativeSceneFrameMetrics RenderScene(
        GpuTexture target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor)
    {
        ValidateTarget(target);
        NativeSceneFrameMetrics metrics = RenderSceneCore(
            new NativeSceneExternalTarget(
                (nuint)target.ViewPtr,
                target.Width,
                target.Height),
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: false,
            damage: null);
        target.NotifyExternalContentChanged();
        return metrics;
    }

    /// <summary>
    /// Renders the installed immutable semantic scene generation while loading
    /// and preserving the complete target before replay.
    /// </summary>
    public NativeSceneFrameMetrics RenderScenePreservingTarget(
        GpuTexture target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor)
    {
        ValidateTarget(target);
        NativeSceneFrameMetrics metrics = RenderSceneCore(
            new NativeSceneExternalTarget(
                (nuint)target.ViewPtr,
                target.Width,
                target.Height),
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: true,
            damage: null);
        target.NotifyExternalContentChanged();
        return metrics;
    }

    /// <summary>
    /// Renders the installed immutable semantic scene generation while
    /// preserving target contents outside an optional logical damage rect.
    /// Complex isolated-layer scenes conservatively fall back to full replay.
    /// Damage replay does not clear the preserved target; the damaged area must
    /// be covered opaquely before translucent or blended content is replayed.
    /// </summary>
    public NativeSceneFrameMetrics RenderScene(
        GpuTexture target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor,
        NativeSceneDamageRect? damage)
    {
        ValidateTarget(target);
        NativeSceneFrameMetrics metrics = RenderSceneCore(
            new NativeSceneExternalTarget(
                (nuint)target.ViewPtr,
                target.Width,
                target.Height),
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: true,
            damage);
        target.NotifyExternalContentChanged();
        return metrics;
    }

    /// <summary>
    /// Renders the installed immutable semantic scene generation directly to
    /// a host-owned WebGPU texture view without acquiring texture ownership.
    /// </summary>
    public NativeSceneFrameMetrics RenderScene(
        NativeSceneExternalTarget target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor)
    {
        ValidateExternalTarget(target);
        return RenderSceneCore(
            target,
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: false,
            damage: null);
    }

    /// <summary>
    /// Renders a host-owned target and captures native owner-thread CPU stages.
    /// This opt-in measurement includes its own cost; it does not measure GPU
    /// execution, queue completion, or physical residency.
    /// </summary>
    public NativeSceneFrameMetrics RenderSceneWithCpuStages(
        NativeSceneExternalTarget target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor)
    {
        ValidateExternalTarget(target);
        return RenderSceneCore(
            target,
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: false,
            damage: null,
            captureCpuStages: true);
    }

    /// <summary>
    /// Renders a host-owned target with explicit physical viewport and per-axis
    /// DPI metadata while capturing native owner-thread CPU stages.
    /// </summary>
    public NativeSceneFrameMetrics RenderSceneWithCpuStages(
        NativeSceneExternalTarget target,
        NativeScenePresentation presentation,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor)
    {
        ValidateExternalTarget(target);
        return RenderSceneCore(
            target,
            presentation.DpiScaleY,
            sceneId,
            generation,
            clearColor,
            preserveTarget: false,
            damage: null,
            presentation,
            captureCpuStages: true);
    }

    /// <summary>
    /// Renders the installed immutable semantic scene generation directly to
    /// a host-owned WebGPU texture view while preserving contents outside an
    /// optional logical damage rectangle.
    /// </summary>
    /// <remarks>
    /// The caller guarantees that the view belongs to this compositor's
    /// device, matches its configured format, permits render-attachment use,
    /// and remains alive through submission completion. This overload exists
    /// for swapchain hosts that already own the acquired view and must not
    /// transfer its texture reference into a managed wrapper.
    /// </remarks>
    public NativeSceneFrameMetrics RenderScene(
        NativeSceneExternalTarget target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor,
        NativeSceneDamageRect? damage)
    {
        ValidateExternalTarget(target);
        return RenderSceneCore(
            target,
            dpiScale,
            sceneId,
            generation,
            clearColor,
            preserveTarget: true,
            damage);
    }

    /// <summary>
    /// Submits explicit physical viewport and per-axis DPI metadata. The native
    /// backend rejects mappings it cannot execute completely. Existing uniform
    /// overloads retain their original full-target behavior.
    /// </summary>
    public NativeSceneFrameMetrics RenderScene(
        NativeSceneExternalTarget target,
        NativeScenePresentation presentation,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor,
        bool preserveTarget = false,
        NativeSceneDamageRect? damage = null)
    {
        ValidateExternalTarget(target);
        return RenderSceneCore(target, presentation.DpiScaleY, sceneId, generation,
            clearColor, preserveTarget, damage, presentation);
    }

    private NativeSceneFrameMetrics RenderSceneCore(
        NativeSceneExternalTarget target,
        float dpiScale,
        ulong sceneId,
        ulong generation,
        Vector4 clearColor,
        bool preserveTarget,
        NativeSceneDamageRect? damage,
        NativeScenePresentation? presentation = null,
        bool captureCpuStages = false)
    {
        if (damage is { } value &&
            (!float.IsFinite(value.X) || !float.IsFinite(value.Y) ||
             !float.IsFinite(value.Width) || !float.IsFinite(value.Height) ||
             value.Width <= 0f || value.Height <= 0f))
        {
            throw new ArgumentOutOfRangeException(nameof(damage));
        }
        NativeMethods.ScenePresentation nativePresentation = presentation?.ToNative(target.Width, target.Height) ?? default;
        var frame = new NativeMethods.SceneFrame
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrame>(),
            Width = target.Width,
            Height = target.Height,
            DpiScale = dpiScale,
            TargetView = target.TextureView,
            ClearColor = new NativeMethods.NativeColor
            {
                R = clearColor.X,
                G = clearColor.Y,
                B = clearColor.Z,
                A = clearColor.W
            },
            SceneId = sceneId,
            Generation = generation,
            Flags = (preserveTarget ? SceneFramePreserveTargetFlag : 0U) |
                (damage.HasValue ? SceneFrameDamageRectFlag : 0U) |
                (presentation.HasValue ? (uint)NativeMethods.SceneFramePresentationFlag : 0U) |
                (captureCpuStages ? (uint)NativeMethods.SceneFrameCpuStagesFlag : 0U),
            DamageX = damage?.X ?? 0f,
            DamageY = damage?.Y ?? 0f,
            DamageWidth = damage?.Width ?? 0f,
            DamageHeight = damage?.Height ?? 0f,
            Presentation = nativePresentation
        };
        var metrics = new NativeMethods.SceneFrameMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>()
        };
        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            var status = NativeRendererInterop.RenderScene(
                _interopKind, _engine, &frame, &metrics);
            if (status != NativeRendererStatus.Success)
            {
                throw new NativeRendererException(status, ReadLastError());
            }
        }
        return new NativeSceneFrameMetrics(
            metrics.CommandCount,
            metrics.DrawCallCount,
            metrics.FamilySwitchCount,
            metrics.SubmissionCount,
            metrics.VertexUploadBytes,
            metrics.IndexUploadBytes,
            metrics.TextureUploadBytes,
            metrics.UniformUploadBytes,
            metrics.CoverageStagingBytes,
            metrics.PayloadHash,
            metrics.BrushUploadBytes,
            metrics.GradientStopUploadBytes,
            metrics.TextStyleUploadBytes,
            metrics.ColorGlyphUploadBytes)
        {
            CpuPreflightNanoseconds = metrics.CpuPreflightNanoseconds,
            CpuResourceNanoseconds = metrics.CpuResourceNanoseconds,
            CpuEncodeNanoseconds = metrics.CpuEncodeNanoseconds,
            CpuFlushNanoseconds = metrics.CpuFlushNanoseconds,
            CpuFinalizeNanoseconds = metrics.CpuFinalizeNanoseconds,
            CpuTotalNanoseconds = metrics.CpuTotalNanoseconds,
        };
    }

    /// <summary>
    /// Runs the native pointer-free stream validator without creating or
    /// mutating a renderer instance.
    /// </summary>
    public static NativeSceneUpdateMetrics ValidateScene(
        ReadOnlySpan<byte> stream) =>
        ValidateScene(stream, NativeRendererInteropKind.WgpuNative);

    internal static NativeSceneUpdateMetrics ValidateScene(
        ReadOnlySpan<byte> stream,
        NativeRendererInteropKind interopKind)
    {
        if (stream.IsEmpty)
        {
            throw new ArgumentException(
                "A semantic scene stream cannot be empty.",
                nameof(stream));
        }
        var metrics = new NativeMethods.SceneMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.SceneMetrics>()
        };
        fixed (byte* streamPointer = stream)
        {
            var status = NativeRendererInterop.ValidateScene(
                interopKind,
                streamPointer,
                (nuint)stream.Length,
                &metrics);
            if (status != NativeRendererStatus.Success)
            {
                throw new NativeRendererException(
                    status,
                    $"The semantic scene stream failed validation at byte {metrics.ErrorOffset} ({metrics.ValidationError}).");
            }
        }
        return ToSceneMetrics(metrics);
    }

    public NativeFrameMetrics Render(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeSolidRectangle> rectangles,
        Vector4 clearColor,
        NativeDrawState drawState = default)
    {
        ValidateTarget(target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (NativeSolidRectangle* rectanglePointer = rectangles)
        {
            var frame = new NativeMethods.Frame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.Frame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                Rectangles = rectanglePointer,
                RectangleCount = (nuint)rectangles.Length,
                DrawState = &nativeDrawState
            };
            var metrics = new NativeMethods.FrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.FrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.Render(
                    _interopKind, _engine, &frame, &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativeFrameMetrics(
                metrics.DrawCallCount,
                metrics.VertexCount,
                metrics.VertexUploadBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount);
        }
    }

    public NativeAnalyticFrameMetrics RenderAnalytic(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeAnalyticPrimitive> primitives,
        Vector4 clearColor,
        NativeDrawState drawState = default)
    {
        ValidateTarget(target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (NativeAnalyticPrimitive* primitivePointer = primitives)
        {
            var frame = new NativeMethods.AnalyticFrame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.AnalyticFrame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                Primitives = primitivePointer,
                PrimitiveCount = (nuint)primitives.Length,
                DrawState = &nativeDrawState
            };
            var metrics = new NativeMethods.AnalyticFrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.AnalyticFrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.RenderAnalytic(
                    _interopKind,
                    _engine,
                    &frame,
                    &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativeAnalyticFrameMetrics(
                metrics.DrawCallCount,
                metrics.VertexCount,
                metrics.IndexCount,
                metrics.VertexUploadBytes,
                metrics.IndexUploadBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount);
        }
    }

    public NativeGeometryFrameMetrics RenderGeometry(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeGeometryPrimitive> primitives,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default)
    {
        return RenderGeometry(
            target,
            dpiScale,
            primitives,
            ReadOnlySpan<Vector2>.Empty,
            ReadOnlySpan<NativePolyline>.Empty,
            ReadOnlySpan<double>.Empty,
            ReadOnlySpan<NativeDashStyle>.Empty,
            ReadOnlySpan<NativeSpline>.Empty,
            clearColor,
            capturePayloadHash,
            contentRevision,
            drawState);
    }

    public NativeGeometryFrameMetrics RenderGeometry(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeGeometryPrimitive> primitives,
        ReadOnlySpan<Vector2> points,
        ReadOnlySpan<NativePolyline> polylines,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default)
    {
        return RenderGeometry(
            target,
            dpiScale,
            primitives,
            points,
            polylines,
            ReadOnlySpan<double>.Empty,
            ReadOnlySpan<NativeDashStyle>.Empty,
            ReadOnlySpan<NativeSpline>.Empty,
            clearColor,
            capturePayloadHash,
            contentRevision,
            drawState);
    }

    public NativeGeometryFrameMetrics RenderGeometry(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeGeometryPrimitive> primitives,
        ReadOnlySpan<Vector2> points,
        ReadOnlySpan<NativePolyline> polylines,
        ReadOnlySpan<double> doubles,
        ReadOnlySpan<NativeSpline> splines,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default)
    {
        return RenderGeometry(
            target,
            dpiScale,
            primitives,
            points,
            polylines,
            doubles,
            ReadOnlySpan<NativeDashStyle>.Empty,
            splines,
            clearColor,
            capturePayloadHash,
            contentRevision,
            drawState);
    }

    public NativeGeometryFrameMetrics RenderGeometry(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeGeometryPrimitive> primitives,
        ReadOnlySpan<Vector2> points,
        ReadOnlySpan<NativePolyline> polylines,
        ReadOnlySpan<double> doubles,
        ReadOnlySpan<NativeDashStyle> dashStyles,
        ReadOnlySpan<NativeSpline> splines,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default)
    {
        ValidateTarget(target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (NativeGeometryPrimitive* primitivePointer = primitives)
        fixed (Vector2* pointPointer = points)
        fixed (NativePolyline* polylinePointer = polylines)
        fixed (double* doublePointer = doubles)
        fixed (NativeDashStyle* dashStylePointer = dashStyles)
        fixed (NativeSpline* splinePointer = splines)
        {
            var frame = new NativeMethods.GeometryFrame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.GeometryFrame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                Primitives = primitivePointer,
                PrimitiveCount = (nuint)primitives.Length,
                Flags = (capturePayloadHash
                        ? NativeMethods.GeometryFrameCapturePayloadHash
                        : 0U) |
                    (contentRevision != 0U
                        ? NativeMethods.GeometryFrameRetainCompiledPayload
                        : 0U),
                Reserved = contentRevision,
                Points = pointPointer,
                PointCount = (nuint)points.Length,
                Polylines = polylinePointer,
                PolylineCount = (nuint)polylines.Length,
                Doubles = doublePointer,
                DoubleCount = (nuint)doubles.Length,
                DashStyles = dashStylePointer,
                DashStyleCount = (nuint)dashStyles.Length,
                Splines = splinePointer,
                SplineCount = (nuint)splines.Length,
                DrawState = &nativeDrawState
            };
            var metrics = new NativeMethods.GeometryFrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.GeometryFrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.RenderGeometry(
                    _interopKind,
                    _engine,
                    &frame,
                    &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativeGeometryFrameMetrics(
                metrics.DrawCallCount,
                metrics.VertexCount,
                metrics.IndexCount,
                metrics.VertexUploadBytes,
                metrics.IndexUploadBytes,
                metrics.BrushUploadBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount,
                metrics.PayloadHash);
        }
    }

    public NativePathFrameMetrics RenderPaths(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativePathFill> paths,
        ReadOnlySpan<NativePathSegment> segments,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default,
        ReadOnlySpan<NativePathBooleanNode> booleanNodes = default,
        NativeSignedWindingExecutionPreference signedWindingExecution =
            NativeSignedWindingExecutionPreference.Fastest)
    {
        ValidateTarget(target);
        if (!Enum.IsDefined(signedWindingExecution))
        {
            throw new ArgumentOutOfRangeException(
                nameof(signedWindingExecution));
        }
        NativeSignedWindingExecutionPath signedWindingExecutionPath =
            signedWindingExecution ==
                NativeSignedWindingExecutionPreference.StagedVectorCompute
                ? NativeSignedWindingExecutionPath.StagedVectorCompute
                : NativeSignedWindingExecutionPath.InlineVectorCompute;
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (NativePathFill* pathPointer = paths)
        fixed (NativePathSegment* segmentPointer = segments)
        fixed (NativePathBooleanNode* booleanNodePointer = booleanNodes)
        {
            var frame = new NativeMethods.PathFrame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.PathFrame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                Paths = pathPointer,
                PathCount = (nuint)paths.Length,
                Segments = segmentPointer,
                SegmentCount = (nuint)segments.Length,
                Flags = (capturePayloadHash
                        ? NativeMethods.GeometryFrameCapturePayloadHash
                        : 0U) |
                    (contentRevision != 0U
                        ? NativeMethods.GeometryFrameRetainCompiledPayload
                        : 0U) |
                    (signedWindingExecutionPath ==
                        NativeSignedWindingExecutionPath.StagedVectorCompute
                        ? NativeMethods.PathFrameStagedSignedWinding
                        : 0U),
                ContentRevision = contentRevision,
                DrawState = &nativeDrawState,
                BooleanNodes = booleanNodePointer,
                BooleanNodeCount = (nuint)booleanNodes.Length
            };
            var metrics = new NativeMethods.PathFrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.PathFrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.RenderPaths(
                    _interopKind, _engine, &frame, &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativePathFrameMetrics(
                metrics.DrawCallCount,
                metrics.VertexCount,
                metrics.IndexCount,
                metrics.RasterizedPathCount,
                metrics.AtlasWidth,
                metrics.AtlasHeight,
                metrics.AtlasGeneration,
                metrics.VertexUploadBytes,
                metrics.IndexUploadBytes,
                metrics.BrushUploadBytes,
                metrics.PathUploadBytes,
                metrics.CoverageStagingBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount,
                metrics.PayloadHash,
                signedWindingExecutionPath);
        }
    }

    public NativeGlyphFrameMetrics RenderGlyphs(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<NativeGlyphOutline> outlines,
        ReadOnlySpan<NativePathSegment> segments,
        ReadOnlySpan<NativePositionedGlyph> glyphs,
        Vector4 clearColor,
        bool capturePayloadHash = false,
        uint contentRevision = 0,
        NativeDrawState drawState = default)
    {
        ValidateTarget(target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (NativeGlyphOutline* outlinePointer = outlines)
        fixed (NativePathSegment* segmentPointer = segments)
        fixed (NativePositionedGlyph* glyphPointer = glyphs)
        {
            var frame = new NativeMethods.GlyphFrame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.GlyphFrame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                Outlines = outlinePointer,
                OutlineCount = (nuint)outlines.Length,
                Segments = segmentPointer,
                SegmentCount = (nuint)segments.Length,
                Glyphs = glyphPointer,
                GlyphCount = (nuint)glyphs.Length,
                Flags = (capturePayloadHash
                        ? NativeMethods.GeometryFrameCapturePayloadHash
                        : 0U) |
                    (contentRevision != 0U
                        ? NativeMethods.GeometryFrameRetainCompiledPayload
                        : 0U),
                ContentRevision = contentRevision,
                DrawState = &nativeDrawState
            };
            var metrics = new NativeMethods.GlyphFrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.GlyphFrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.RenderGlyphs(
                    _interopKind,
                    _engine,
                    &frame,
                    &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativeGlyphFrameMetrics(
                metrics.DrawCallCount,
                metrics.GlyphCount,
                metrics.RasterizedGlyphCount,
                metrics.AtlasWidth,
                metrics.AtlasHeight,
                metrics.AtlasGeneration,
                metrics.AtlasGrowthCount,
                metrics.InstanceUploadBytes,
                metrics.OutlineUploadBytes,
                metrics.CoverageStagingBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount,
                metrics.PayloadHash);
        }
    }

    /// <summary>
    /// Renders the exact independently owned hinted paragraph frame through
    /// this compositor's selected provider. No font execution or layout occurs.
    /// The prepared target, view generation, dimensions and DPI remain exact;
    /// this explicit flags-zero frame does not select source Display formatting.
    /// </summary>
    public NativeGlyphFrameMetrics RenderHintedParagraphFrame(
        GpuTexture target, NativeHintedParagraphFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        using var use = frame.Acquire();
        var metrics = new NativeMethods.GlyphFrameMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.GlyphFrameMetrics>()
        };
        lock (_context.RenderLock)
        {
            ValidateTarget(target);
            ThrowIfGpuUnavailable();
            frame.BorrowForRender(use.Handle, target, out var nativeFrame);
            // Stock CPU ownership is leased above; only the selected renderer
            // receives its own engine. Never send a Dawn engine to stock APIs.
            var status = NativeRendererInterop.RenderGlyphs(
                _interopKind, _engine, &nativeFrame, &metrics);
            if (status != NativeRendererStatus.Success)
                throw new NativeRendererException(status, ReadLastError());
            target.NotifyExternalContentChanged();
            GC.KeepAlive(target);
            GC.KeepAlive(frame);
        }
        return new NativeGlyphFrameMetrics(
            metrics.DrawCallCount, metrics.GlyphCount, metrics.RasterizedGlyphCount,
            metrics.AtlasWidth, metrics.AtlasHeight, metrics.AtlasGeneration,
            metrics.AtlasGrowthCount, metrics.InstanceUploadBytes, metrics.OutlineUploadBytes,
            metrics.CoverageStagingBytes, metrics.UniformUploadBytes,
            metrics.SubmissionCount, metrics.PayloadHash);
    }

    /// <summary>
    /// Uploads a retained straight-alpha RGBA8 image and renders it through
    /// the native WebGPU image pipeline.
    /// </summary>
    /// <remarks>
    /// The sampling parameters match the managed compositor contract. Only
    /// <see cref="NativeImageSampling.LinearMipmap"/> accepts anisotropy from
    /// one through sixteen; zero canonicalizes to one. Upload-backed images
    /// expose their base mip only; this API does not generate a mip chain.
    /// </remarks>
    public NativeImageFrameMetrics RenderImage(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<byte> rgbaPixels,
        uint imageWidth,
        uint imageHeight,
        uint rowBytes,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        Vector4 clearColor,
        uint imageRevision,
        uint contentRevision,
        NativeDrawState drawState = default) =>
        RenderImage(
            target,
            dpiScale,
            rgbaPixels,
            imageWidth,
            imageHeight,
            rowBytes,
            sourceRect,
            destinationRect,
            transform,
            opacity,
            sampling,
            clearColor,
            imageRevision,
            contentRevision,
            drawState,
            1,
            0f,
            0.5f);

    public NativeImageFrameMetrics RenderImage(
        GpuTexture target,
        float dpiScale,
        ReadOnlySpan<byte> rgbaPixels,
        uint imageWidth,
        uint imageHeight,
        uint rowBytes,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        Vector4 clearColor,
        uint imageRevision,
        uint contentRevision,
        NativeDrawState drawState = default,
        byte maxAnisotropy = 1,
        float cubicB = 0f,
        float cubicC = 0.5f)
    {
        ValidateTarget(target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);

        fixed (byte* pixelPointer = rgbaPixels)
        {
            var frame = new NativeMethods.ImageFrame
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrame>(),
                Width = target.Width,
                Height = target.Height,
                DpiScale = dpiScale,
                TargetView = (nuint)target.ViewPtr,
                ClearColor = new NativeMethods.NativeColor
                {
                    R = clearColor.X,
                    G = clearColor.Y,
                    B = clearColor.Z,
                    A = clearColor.W
                },
                RgbaPixels = pixelPointer,
                PixelBytes = (nuint)rgbaPixels.Length,
                ImageWidth = imageWidth,
                ImageHeight = imageHeight,
                RowBytes = rowBytes,
                Sampling = sampling,
                ImageRevision = imageRevision,
                ContentRevision = contentRevision,
                SourceRect = sourceRect,
                DestinationRect = destinationRect,
                Transform = transform,
                Opacity = opacity,
                Reserved = 0U,
                ExternalSourceView = 0U,
                SourceFlags = 0U,
                Reserved2 = 0U,
                DrawState = &nativeDrawState,
                CubicB = cubicB,
                CubicC = cubicC,
                MaxAnisotropy = maxAnisotropy,
                Reserved3 = 0U
            };
            var metrics = new NativeMethods.ImageFrameMetrics
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrameMetrics>()
            };

            lock (_context.RenderLock)
            {
                ThrowIfGpuUnavailable();
                var status = NativeRendererInterop.RenderImage(
                    _interopKind,
                    _engine,
                    &frame,
                    &metrics);
                GC.KeepAlive(drawState.GroupMask.ClipChain);
                GC.KeepAlive(drawState.GroupEffectChain);
                if (status != NativeRendererStatus.Success)
                {
                    throw new NativeRendererException(status, ReadLastError());
                }
                target.NotifyExternalContentChanged();
            }
            return new NativeImageFrameMetrics(
                metrics.DrawCallCount,
                metrics.VertexCount,
                metrics.IndexCount,
                metrics.TextureGeneration,
                metrics.VertexUploadBytes,
                metrics.IndexUploadBytes,
                metrics.TextureUploadBytes,
                metrics.UniformUploadBytes,
                metrics.SubmissionCount,
                metrics.PayloadHash);
        }
    }

    /// <summary>
    /// Samples an existing texture from the compositor's WebGPU device
    /// without transferring its pixels through the native ABI.
    /// </summary>
    /// <remarks>
    /// The native renderer retains the source view until another image source
    /// replaces it or this compositor is disposed. Keep <paramref name="source"/>
    /// alive and undisposed for that interval. Increment
    /// <paramref name="sourceRevision"/> after producer work changes the source
    /// contents and increment <paramref name="contentRevision"/> when the draw
    /// rectangle, transform, opacity, or sampling state changes. The complete
    /// managed sampler contract is supported. Mipmap modes sample mip levels
    /// exposed by the producer-owned <paramref name="source"/> view; the
    /// renderer does not generate them.
    /// </remarks>
    public NativeImageFrameMetrics RenderExternalImage(
        GpuTexture target,
        GpuTexture source,
        float dpiScale,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        Vector4 clearColor,
        uint sourceRevision,
        uint contentRevision,
        NativeDrawState drawState = default) =>
        RenderExternalImage(
            target,
            source,
            dpiScale,
            sourceRect,
            destinationRect,
            transform,
            opacity,
            sampling,
            clearColor,
            sourceRevision,
            contentRevision,
            drawState,
            1,
            0f,
            0.5f);

    public NativeImageFrameMetrics RenderExternalImage(
        GpuTexture target,
        GpuTexture source,
        float dpiScale,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        Vector4 clearColor,
        uint sourceRevision,
        uint contentRevision,
        NativeDrawState drawState = default,
        byte maxAnisotropy = 1,
        float cubicB = 0f,
        float cubicC = 0.5f)
    {
        ValidateTarget(target);
        ValidateImageSource(source, target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);
        var frame = new NativeMethods.ImageFrame
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrame>(),
            Width = target.Width,
            Height = target.Height,
            DpiScale = dpiScale,
            TargetView = (nuint)target.ViewPtr,
            ClearColor = new NativeMethods.NativeColor
            {
                R = clearColor.X,
                G = clearColor.Y,
                B = clearColor.Z,
                A = clearColor.W
            },
            RgbaPixels = null,
            PixelBytes = 0U,
            ImageWidth = source.Width,
            ImageHeight = source.Height,
            RowBytes = 0U,
            Sampling = sampling,
            ImageRevision = sourceRevision,
            ContentRevision = contentRevision,
            SourceRect = sourceRect,
            DestinationRect = destinationRect,
            Transform = transform,
            Opacity = opacity,
            Reserved = 0U,
            ExternalSourceView = (nuint)source.ViewPtr,
            SourceFlags = ExternalImageSourceViewFlag,
            Reserved2 = 0U,
            ExternalMaskView = 0U,
            MaskWidth = 0U,
            MaskHeight = 0U,
            MaskDestinationRect = default,
            MaskRevision = 0U,
            MaskSampling = NativeImageSampling.Nearest,
            DrawState = &nativeDrawState,
            CubicB = cubicB,
            CubicC = cubicC,
            MaxAnisotropy = maxAnisotropy,
            Reserved3 = 0U
        };
        var metrics = new NativeMethods.ImageFrameMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrameMetrics>()
        };

        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            var status = NativeRendererInterop.RenderImage(
                _interopKind, _engine, &frame, &metrics);
            GC.KeepAlive(drawState.GroupMask.ClipChain);
            GC.KeepAlive(drawState.GroupEffectChain);
            if (status != NativeRendererStatus.Success)
            {
                throw new NativeRendererException(status, ReadLastError());
            }
            target.NotifyExternalContentChanged();
        }
        return new NativeImageFrameMetrics(
            metrics.DrawCallCount,
            metrics.VertexCount,
            metrics.IndexCount,
            metrics.TextureGeneration,
            metrics.VertexUploadBytes,
            metrics.IndexUploadBytes,
            metrics.TextureUploadBytes,
            metrics.UniformUploadBytes,
            metrics.SubmissionCount,
            metrics.PayloadHash);
    }

    /// <summary>
    /// Samples a same-device image through a same-device texture opacity mask
    /// without transferring either payload through the native ABI.
    /// </summary>
    /// <remarks>
    /// The mask red channel is mapped over <paramref name="maskDestinationRect"/>
    /// in logical target coordinates and multiplies source alpha. Both source
    /// views remain retained until replacement or compositor disposal, so both
    /// textures must remain alive for that interval. Source sampling supports
    /// the complete managed sampler contract; mask coverage intentionally
    /// remains nearest or linear.
    /// </remarks>
    public NativeImageFrameMetrics RenderMaskedExternalImage(
        GpuTexture target,
        GpuTexture source,
        GpuTexture mask,
        float dpiScale,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        NativeImageRect maskDestinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        NativeImageSampling maskSampling,
        Vector4 clearColor,
        uint sourceRevision,
        uint maskRevision,
        uint contentRevision,
        NativeDrawState drawState = default) =>
        RenderMaskedExternalImage(
            target,
            source,
            mask,
            dpiScale,
            sourceRect,
            destinationRect,
            maskDestinationRect,
            transform,
            opacity,
            sampling,
            maskSampling,
            clearColor,
            sourceRevision,
            maskRevision,
            contentRevision,
            drawState,
            1,
            0f,
            0.5f);

    public NativeImageFrameMetrics RenderMaskedExternalImage(
        GpuTexture target,
        GpuTexture source,
        GpuTexture mask,
        float dpiScale,
        NativeImageRect sourceRect,
        NativeImageRect destinationRect,
        NativeImageRect maskDestinationRect,
        Matrix3x2 transform,
        float opacity,
        NativeImageSampling sampling,
        NativeImageSampling maskSampling,
        Vector4 clearColor,
        uint sourceRevision,
        uint maskRevision,
        uint contentRevision,
        NativeDrawState drawState = default,
        byte maxAnisotropy = 1,
        float cubicB = 0f,
        float cubicC = 0.5f)
    {
        ValidateTarget(target);
        ValidateImageSource(source, target);
        ValidateImageMask(mask, target);
        NativeMethods.GroupMask nativeGroupMask = default;
        NativeMethods.ClipChain nativeClipChain = default;
        NativeMethods.GroupEffect nativeGroupEffect = default;
        NativeMethods.GroupEffectChain nativeGroupEffectChain = default;
        NativeMethods.GroupEffect* nativeGroupEffects = stackalloc
            NativeMethods.GroupEffect[NativeGroupEffectChain.MaximumEffectCount];
        var nativeDrawState = CreateDrawState(
            drawState,
            target,
            &nativeGroupMask,
            &nativeClipChain,
            &nativeGroupEffect,
            &nativeGroupEffectChain,
            nativeGroupEffects);
        var frame = new NativeMethods.ImageFrame
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrame>(),
            Width = target.Width,
            Height = target.Height,
            DpiScale = dpiScale,
            TargetView = (nuint)target.ViewPtr,
            ClearColor = new NativeMethods.NativeColor
            {
                R = clearColor.X,
                G = clearColor.Y,
                B = clearColor.Z,
                A = clearColor.W
            },
            ImageWidth = source.Width,
            ImageHeight = source.Height,
            Sampling = sampling,
            ImageRevision = sourceRevision,
            ContentRevision = contentRevision,
            SourceRect = sourceRect,
            DestinationRect = destinationRect,
            Transform = transform,
            Opacity = opacity,
            ExternalSourceView = (nuint)source.ViewPtr,
            SourceFlags = ExternalImageSourceViewFlag,
            ExternalMaskView = (nuint)mask.ViewPtr,
            MaskWidth = mask.Width,
            MaskHeight = mask.Height,
            MaskDestinationRect = maskDestinationRect,
            MaskRevision = maskRevision,
            MaskSampling = maskSampling,
            DrawState = &nativeDrawState,
            CubicB = cubicB,
            CubicC = cubicC,
            MaxAnisotropy = maxAnisotropy,
            Reserved3 = 0U
        };
        var metrics = new NativeMethods.ImageFrameMetrics
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.ImageFrameMetrics>()
        };

        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            var status = NativeRendererInterop.RenderImage(
                _interopKind, _engine, &frame, &metrics);
            GC.KeepAlive(drawState.GroupMask.ClipChain);
            GC.KeepAlive(drawState.GroupEffectChain);
            if (status != NativeRendererStatus.Success)
            {
                throw new NativeRendererException(status, ReadLastError());
            }
            target.NotifyExternalContentChanged();
        }
        return new NativeImageFrameMetrics(
            metrics.DrawCallCount,
            metrics.VertexCount,
            metrics.IndexCount,
            metrics.TextureGeneration,
            metrics.VertexUploadBytes,
            metrics.IndexUploadBytes,
            metrics.TextureUploadBytes,
            metrics.UniformUploadBytes,
            metrics.SubmissionCount,
            metrics.PayloadHash);
    }

    public void Dispose()
    {
        DisposeCore();
        GC.SuppressFinalize(this);
    }

    private void OnContextDisposing(WgpuContext context)
    {
        if (ReferenceEquals(context, _context))
        {
            DisposeCore();
        }
    }

    private void DisposeCore()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        WgpuContext.Disposing -= OnContextDisposing;
        var engine = Interlocked.Exchange(ref _engine, 0);
        if (engine == 0)
        {
            return;
        }

        lock (_context.RenderLock)
        {
            NativeRendererInterop.Destroy(_interopKind, engine);
        }
    }

    private bool PollSubmission(NativeSubmissionToken token, bool wait)
    {
        if (!token.IsValid)
        {
            throw new ArgumentOutOfRangeException(
                nameof(token),
                "A native submission token must be non-zero.");
        }

        lock (_context.RenderLock)
        {
            ThrowIfGpuUnavailable();
            if (token.Owner != _engine)
            {
                throw new ArgumentException(
                    "A native submission token belongs to a different compositor.",
                    nameof(token));
            }
            byte complete = 0;
            ThrowForStatus(NativeRendererInterop.PollSubmission(
                _interopKind,
                _engine,
                token.Value,
                wait ? (byte)1 : (byte)0,
                &complete));
            return complete != 0;
        }
    }

    private void ThrowForStatus(NativeRendererStatus status)
    {
        if (status != NativeRendererStatus.Success)
        {
            throw new NativeRendererException(status, ReadLastError());
        }
    }

    private string ReadLastError()
    {
        Span<byte> buffer = stackalloc byte[512];
        fixed (byte* pointer = buffer)
        {
            var required = NativeRendererInterop.GetLastError(
                _interopKind,
                _engine,
                pointer,
                (nuint)buffer.Length);
            if (required == 0)
            {
                return "The ProGPU native renderer returned an unspecified error.";
            }
            var terminator = buffer.IndexOf((byte)0);
            var length = terminator >= 0 ? terminator : buffer.Length;
            return Encoding.UTF8.GetString(buffer[..length]);
        }
    }

    private void ThrowIfDisposed()
    {
        if (IsDisposed || _context.IsDisposed || _engine == 0)
        {
            throw new ObjectDisposedException(nameof(NativeCompositor));
        }
    }

    private void ThrowIfGpuUnavailable()
    {
        ThrowIfDisposed();
        if (!_context.IsDeviceLost)
        {
            return;
        }
        ThrowForStatus(NativeRendererInterop.MarkDeviceLost(
            _interopKind, _engine));
        throw new NativeRendererException(
            NativeRendererStatus.DeviceLost,
            ReadLastError());
    }

    private void ValidateTarget(GpuTexture target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfDisposed();
        if (!ReferenceEquals(target.Context, _context))
        {
            throw new ArgumentException(
                "The target must belong to the native compositor's WebGPU device domain.",
                nameof(target));
        }
        if (target.IsDisposed || target.ViewPtr == null)
        {
            throw new ObjectDisposedException(nameof(target));
        }
        if (target.Format != _targetFormat || target.SampleCount != 1)
        {
            throw new ArgumentException(
                "The target format and sample count must match the native pipeline.",
                nameof(target));
        }
        if ((target.Usage & TextureUsage.RenderAttachment) == 0)
        {
            throw new ArgumentException(
                "The target must allow WebGPU render-attachment usage.",
                nameof(target));
        }
    }

    private void ValidateExternalTarget(NativeSceneExternalTarget target)
    {
        ThrowIfDisposed();
        if (target.TextureView == 0)
        {
            throw new ArgumentException(
                "A live host-owned WebGPU texture view is required.",
                nameof(target));
        }
        if (target.Width == 0 || target.Height == 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(target),
                "A host-owned scene target requires nonzero dimensions.");
        }
    }

    private void ValidateImageSource(GpuTexture source, GpuTexture target)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, target))
        {
            throw new ArgumentException(
                "An external image source cannot also be the active render target.",
                nameof(source));
        }
        if (!ReferenceEquals(source.Context, _context))
        {
            throw new ArgumentException(
                "The external image source must belong to the native compositor's WebGPU device domain.",
                nameof(source));
        }
        if (source.IsDisposed || source.ViewPtr == null)
        {
            throw new ObjectDisposedException(nameof(source));
        }
        if ((source.Usage & TextureUsage.TextureBinding) == 0 ||
            source.SampleCount != 1 ||
            source.AlphaMode != GpuTextureAlphaMode.Straight ||
            source.Format is not (
                TextureFormat.Rgba8Unorm or
                TextureFormat.Bgra8Unorm or
                TextureFormat.Rgba8UnormSrgb or
                TextureFormat.Bgra8UnormSrgb))
        {
            throw new ArgumentException(
                "The first external image lane requires a single-sample bindable straight-alpha RGBA/BGRA 8-bit texture.",
                nameof(source));
        }
    }

    private void ValidateSceneExternalImageSource(
        GpuTexture source,
        NativeSceneExternalImageRole role)
    {
        ArgumentNullException.ThrowIfNull(source);
        ThrowIfDisposed();
        if (!ReferenceEquals(source.Context, _context))
        {
            throw new ArgumentException(
                "The external scene image must belong to the native compositor's WebGPU device domain.",
                nameof(source));
        }
        if (source.IsDisposed || source.ViewPtr == null)
        {
            throw new ObjectDisposedException(nameof(source));
        }
        bool supportedFormat = role switch
        {
            NativeSceneExternalImageRole.Primary => source.Format is
                TextureFormat.Rgba8Unorm or
                TextureFormat.Bgra8Unorm or
                TextureFormat.Rgba8UnormSrgb or
                TextureFormat.Bgra8UnormSrgb or
                TextureFormat.R8Unorm ||
                source.Format == ProGpuTextureFormats.R16Unorm,
            NativeSceneExternalImageRole.Chroma =>
                source.Format == TextureFormat.RG8Unorm ||
                source.Format == ProGpuTextureFormats.RG16Unorm,
            NativeSceneExternalImageRole.Mask =>
                source.Format == TextureFormat.R8Unorm,
            _ => false
        };
        bool supportedAlphaMode = role ==
            NativeSceneExternalImageRole.Primary
                ? source.AlphaMode is
                    GpuTextureAlphaMode.Straight or
                    GpuTextureAlphaMode.Premultiplied
                : source.AlphaMode == GpuTextureAlphaMode.Straight;
        if ((source.Usage & TextureUsage.TextureBinding) == 0 ||
            source.Dimension != GpuTextureDimension.Dimension2D ||
            source.DepthOrArrayLayers != 1 || source.SampleCount != 1 ||
            !supportedAlphaMode ||
            !supportedFormat)
        {
            throw new ArgumentException(
                "External scene images require a role-compatible single-sample bindable 2D texture; primary images may be straight or premultiplied while chroma and mask planes must be straight alpha.",
                nameof(source));
        }
    }

    private void ValidateImageMask(GpuTexture mask, GpuTexture target)
    {
        ArgumentNullException.ThrowIfNull(mask);
        if (ReferenceEquals(mask, target))
        {
            throw new ArgumentException(
                "An image mask cannot also be the active render target.",
                nameof(mask));
        }
        if (!ReferenceEquals(mask.Context, _context))
        {
            throw new ArgumentException(
                "The image mask must belong to the native compositor's WebGPU device domain.",
                nameof(mask));
        }
        if (mask.IsDisposed || mask.ViewPtr == null)
        {
            throw new ObjectDisposedException(nameof(mask));
        }
        if ((mask.Usage & TextureUsage.TextureBinding) == 0 ||
            mask.SampleCount != 1 ||
            mask.Format is not (
                TextureFormat.R8Unorm or
                TextureFormat.Rgba8Unorm or
                TextureFormat.Bgra8Unorm))
        {
            throw new ArgumentException(
                "The initial native image-mask lane requires a single-sample bindable R8/RGBA/BGRA unorm texture.",
                nameof(mask));
        }
    }

    private static NativeDawnMethods.EngineOptions CreateDawnOptions(
        WgpuContext context,
        TextureFormat targetFormat,
        nuint instance,
        nuint device,
        nuint queue,
        nint resolverContext,
        nint resolveProc) => new()
        {
            StructSize = (uint)Unsafe.SizeOf<NativeDawnMethods.EngineOptions>(),
            NativeAbiVersion = NativeMethods.AbiVersion,
            AdapterAbiVersion = NativeDawnMethods.AdapterAbiVersion,
            ProviderAbiVersion = NativeDawnMethods.RequiredProviderAbiVersion,
            TargetFormat = ToNativeFormat(targetFormat),
            ResolverContext = resolverContext,
            ResolveProc = resolveProc,
            Instance = instance,
            Device = device,
            Queue = queue,
            Flags = GetEngineFlags(context)
        };

    private static NativeRendererTextureFormat ToNativeFormat(
        TextureFormat format) => format switch
        {
            TextureFormat.Rgba8Unorm => NativeRendererTextureFormat.Rgba8Unorm,
            TextureFormat.Bgra8Unorm => NativeRendererTextureFormat.Bgra8Unorm,
            TextureFormat.Rgba8UnormSrgb => NativeRendererTextureFormat.Rgba8UnormSrgb,
            TextureFormat.Bgra8UnormSrgb => NativeRendererTextureFormat.Bgra8UnormSrgb,
            _ => throw new NotSupportedException(
                $"The initial native renderer does not support {format} targets.")
        };

    private NativeMethods.DrawState CreateDrawState(
        NativeDrawState state,
        GpuTexture target,
        NativeMethods.GroupMask* nativeGroupMask,
        NativeMethods.ClipChain* nativeClipChain,
        NativeMethods.GroupEffect* nativeGroupEffect,
        NativeMethods.GroupEffectChain* nativeGroupEffectChain,
        NativeMethods.GroupEffect* nativeGroupEffects)
    {
        nuint groupMaskPointer = 0U;
        if (state.GroupMask.IsEnabled)
        {
            *nativeGroupMask = CreateGroupMask(
                state.GroupMask,
                target,
                nativeClipChain);
            groupMaskPointer = (nuint)nativeGroupMask;
        }

        nuint groupEffectPointer = 0U;
        nuint groupEffectChainPointer = 0U;
        if (state.GroupEffect.IsEnabled && state.GroupEffectChain is not null)
        {
            throw new ArgumentException(
                "A native draw state cannot specify both one effect and an effect chain.",
                nameof(state));
        }
        if (state.GroupEffect.IsEnabled)
        {
            *nativeGroupEffect = CreateGroupEffect(state.GroupEffect);
            groupEffectPointer = (nuint)nativeGroupEffect;
        }
        else if (state.GroupEffectChain is { } chain)
        {
            ReadOnlySpan<NativeGroupEffect> effects = chain.Effects;
            for (int index = 0; index < effects.Length; index++)
            {
                nativeGroupEffects[index] = CreateGroupEffect(effects[index]);
            }
            *nativeGroupEffectChain = new NativeMethods.GroupEffectChain
            {
                StructSize = (uint)Unsafe.SizeOf<NativeMethods.GroupEffectChain>(),
                EffectCount = (uint)effects.Length,
                Revision = chain.Revision,
                Effects = nativeGroupEffects
            };
            groupEffectChainPointer = (nuint)nativeGroupEffectChain;
        }

        return new NativeMethods.DrawState
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.DrawState>(),
            Flags = (uint)state.Flags,
            Opacity = state.EffectiveOpacity,
            Reserved = 0U,
            ClipRect = state.ClipRect,
            GroupOpacity = state.EffectiveGroupOpacity,
            GroupRevision = state.GroupRevision,
            GroupMask = groupMaskPointer,
            GroupEffect = groupEffectPointer,
            GroupEffectChain = groupEffectChainPointer,
            GroupBlendMode = state.EffectiveGroupBlendMode,
            Reserved2 = 0U
        };
    }

    private static ulong GetEngineFlags(
        WgpuContext context,
        NativeEngineOptionsFlags extraFlags = NativeEngineOptionsFlags.None) =>
        (ulong)extraFlags |
        (context.HitTestExecutionPath == GpuHitTestExecutionPreference.OrderedStages
            ? NativeMethods.EngineOrderedHitQueries : 0UL) |
        (context.ImageSamplingPreference == GpuImageSamplingPreference.NativeSampler
            ? NativeMethods.EngineImageRequireNativeSampling : 0UL) |
        (context.ImageSamplingPath == GpuImageSamplingPath.ExplicitShader
            ? NativeMethods.EngineImageExplicitShaderSampling : 0UL) |
        (context.GlyphRasterizationPath switch
        {
            GpuComputeExecutionPath.NativeCompute => 0UL,
            GpuComputeExecutionPath.RasterShader =>
                NativeMethods.EngineGlyphRasterShaderFallback,
            GpuComputeExecutionPath.IntrinsicSimdCpu =>
                NativeMethods.EngineGlyphIntrinsicSimdCpuFallback,
            GpuComputeExecutionPath.ScalarCpu =>
                NativeMethods.EngineGlyphScalarCpuFallback,
            _ => throw new ArgumentOutOfRangeException(nameof(context))
        });

    private static NativeMethods.GroupEffect CreateGroupEffect(
        NativeGroupEffect effect)
    {
        const float MaximumSigma = 128f / 3f;
        bool isGaussian = effect.Kind == NativeGroupEffectKind.GaussianBlur;
        bool isBox = effect.Kind == NativeGroupEffectKind.BoxBlur;
        bool isDropShadow = effect.Kind == NativeGroupEffectKind.DropShadow;
        bool invalidColor = !float.IsFinite(effect.Color.X) ||
            !float.IsFinite(effect.Color.Y) ||
            !float.IsFinite(effect.Color.Z) ||
            !float.IsFinite(effect.Color.W) ||
            effect.Color.X < 0f || effect.Color.X > 1f ||
            effect.Color.Y < 0f || effect.Color.Y > 1f ||
            effect.Color.Z < 0f || effect.Color.Z > 1f ||
            effect.Color.W < 0f || effect.Color.W > 1f;
        float maximumExtent = isBox ? 128f : MaximumSigma;
        bool requiresPositiveExtent = isGaussian || isBox;
        if ((!isGaussian && !isBox && !isDropShadow) ||
            !float.IsFinite(effect.SigmaX) ||
            !float.IsFinite(effect.SigmaY) ||
            effect.SigmaX < (requiresPositiveExtent ? 0.01f : 0f) ||
            effect.SigmaX > maximumExtent ||
            effect.SigmaY < (requiresPositiveExtent ? 0.01f : 0f) ||
            effect.SigmaY > maximumExtent ||
            (isDropShadow &&
             (!float.IsFinite(effect.Offset.X) ||
              !float.IsFinite(effect.Offset.Y) || invalidColor)) ||
            effect.Revision == 0U)
        {
            throw new ArgumentException(
                "A native group effect requires valid finite parameters, bounded blur extent, normalized drop-shadow color, and a nonzero revision.",
                nameof(effect));
        }

        return new NativeMethods.GroupEffect
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.GroupEffect>(),
            Kind = effect.Kind,
            Revision = effect.Revision,
            SigmaX = effect.SigmaX,
            SigmaY = effect.SigmaY,
            OffsetX = effect.Offset.X,
            OffsetY = effect.Offset.Y,
            ColorR = effect.Color.X,
            ColorG = effect.Color.Y,
            ColorB = effect.Color.Z,
            ColorA = effect.Color.W
        };
    }

    private NativeMethods.GroupMask CreateGroupMask(
        NativeGroupMask mask,
        GpuTexture target,
        NativeMethods.ClipChain* nativeClipChain)
    {
        switch (mask.Kind)
        {
            case NativeGroupMaskKind.Texture:
            {
                GpuTexture texture = mask.Texture ?? throw new ArgumentException(
                    "A native texture group mask requires a texture.",
                    nameof(mask));
                ValidateGroupMaskTexture(texture, target);
                if (!IsFinitePositiveRect(mask.DestinationRect) ||
                    mask.Sampling is not (
                        NativeImageSampling.Nearest or
                        NativeImageSampling.Linear) ||
                    mask.Revision == 0U)
                {
                    throw new ArgumentException(
                        "A native texture group mask requires a finite positive destination, supported sampling, and a nonzero revision.",
                        nameof(mask));
                }

                return new NativeMethods.GroupMask
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeMethods.GroupMask>(),
                    Kind = NativeGroupMaskKind.Texture,
                    ExternalView = (nuint)texture.ViewPtr,
                    Width = texture.Width,
                    Height = texture.Height,
                    Sampling = mask.Sampling,
                    TextureFormat = ToNativeMaskFormat(texture.Format),
                    Revision = mask.Revision,
                    DestinationRect = mask.DestinationRect,
                    Transform = Matrix3x2.Identity,
                    Opacity = 1f
                };
            }
            case NativeGroupMaskKind.RoundedRectangle:
            {
                if (!IsFinitePositiveRect(mask.Bounds) ||
                    !IsFinite(mask.Transform) ||
                    MathF.Abs(mask.Transform.GetDeterminant()) <= 0.000001f ||
                    !IsFiniteNonNegative(mask.CornerRadiiX) ||
                    !IsFiniteNonNegative(mask.CornerRadiiY) ||
                    !float.IsFinite(mask.Opacity) ||
                    mask.Opacity < 0f || mask.Opacity > 1f)
                {
                    throw new ArgumentException(
                        "A native rounded group mask requires finite positive bounds, an invertible transform, nonnegative radii, and opacity in [0,1].",
                        nameof(mask));
                }

                return new NativeMethods.GroupMask
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeMethods.GroupMask>(),
                    Kind = NativeGroupMaskKind.RoundedRectangle,
                    Sampling = NativeImageSampling.Linear,
                    Bounds = mask.Bounds,
                    Transform = mask.Transform,
                    CornerRadiiX = mask.CornerRadiiX,
                    CornerRadiiY = mask.CornerRadiiY,
                    Opacity = mask.Opacity
                };
            }
            case NativeGroupMaskKind.VectorClipChain:
            {
                NativeClipChain chain = mask.ClipChain ??
                    throw new ArgumentException(
                        "A native vector group mask requires a retained clip chain.",
                        nameof(mask));
                if (mask.Revision == 0U)
                {
                    throw new ArgumentException(
                        "A native vector group mask requires a nonzero revision.",
                        nameof(mask));
                }

                *nativeClipChain = new NativeMethods.ClipChain
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeMethods.ClipChain>(),
                    Flags = chain.SignedWindingExecutionPath ==
                        NativeSignedWindingExecutionPath.StagedVectorCompute
                        ? NativeMethods.ClipChainStagedSignedWinding
                        : 0U,
                    Paths = chain.Paths,
                    PathCount = (nuint)chain.PathCount,
                    Segments = chain.Segments,
                    SegmentCount = (nuint)chain.SegmentCount,
                    BooleanNodes = chain.BooleanNodes,
                    BooleanNodeCount = (nuint)chain.BooleanNodeCount
                };
                return new NativeMethods.GroupMask
                {
                    StructSize = (uint)Unsafe.SizeOf<NativeMethods.GroupMask>(),
                    Kind = NativeGroupMaskKind.VectorClipChain,
                    Sampling = NativeImageSampling.Linear,
                    Revision = mask.Revision,
                    Transform = Matrix3x2.Identity,
                    Opacity = 1f,
                    ClipChain = nativeClipChain
                };
            }
            default:
                throw new ArgumentException(
                    "The native group mask kind is unsupported.",
                    nameof(mask));
        }
    }

    private void ValidateGroupMaskTexture(GpuTexture mask, GpuTexture target)
    {
        if (ReferenceEquals(mask, target))
        {
            throw new ArgumentException(
                "A group mask cannot also be the active render target.",
                nameof(mask));
        }
        if (!ReferenceEquals(mask.Context, _context))
        {
            throw new ArgumentException(
                "The group mask must belong to the native compositor's WebGPU device domain.",
                nameof(mask));
        }
        if (mask.IsDisposed || mask.ViewPtr == null)
        {
            throw new ObjectDisposedException(nameof(mask));
        }
        if ((mask.Usage & TextureUsage.TextureBinding) == 0 ||
            mask.SampleCount != 1 || mask.Width > 16384U ||
            mask.Height > 16384U ||
            mask.Format is not (
                TextureFormat.R8Unorm or
                TextureFormat.Rgba8Unorm or
                TextureFormat.Bgra8Unorm))
        {
            throw new ArgumentException(
                "A native group mask requires a single-sample bindable R8/RGBA/BGRA unorm texture no larger than 16384 pixels per axis.",
                nameof(mask));
        }
    }

    private static NativeMaskTextureFormat ToNativeMaskFormat(
        TextureFormat format) => format switch
        {
            TextureFormat.R8Unorm => NativeMaskTextureFormat.R8Unorm,
            TextureFormat.Rgba8Unorm => NativeMaskTextureFormat.Rgba8Unorm,
            TextureFormat.Bgra8Unorm => NativeMaskTextureFormat.Bgra8Unorm,
            _ => throw new NotSupportedException(
                $"The native group mask does not support {format}.")
        };

    private static bool IsFinitePositiveRect(NativeImageRect rect) =>
        float.IsFinite(rect.X) && float.IsFinite(rect.Y) &&
        float.IsFinite(rect.Width) && float.IsFinite(rect.Height) &&
        rect.Width > 0f && rect.Height > 0f;

    private static bool IsFinite(Matrix3x2 matrix) =>
        float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) &&
        float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) &&
        float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32);

    private static bool IsFiniteNonNegative(Vector4 value) =>
        float.IsFinite(value.X) && value.X >= 0f &&
        float.IsFinite(value.Y) && value.Y >= 0f &&
        float.IsFinite(value.Z) && value.Z >= 0f &&
        float.IsFinite(value.W) && value.W >= 0f;

    private static NativeSceneUpdateMetrics ToSceneMetrics(
        NativeMethods.SceneMetrics metrics) => new(
            metrics.CommandCount,
            metrics.ResourceCount,
            metrics.DrawCount,
            metrics.MaximumStackDepth,
            metrics.ValidationError,
            metrics.ErrorOffset,
            metrics.SceneId,
            metrics.Generation,
            metrics.SnapshotBytes,
            metrics.PayloadBytes,
            (metrics.Flags & NativeMethods.SceneMetricsSnapshotReused) != 0U);
}

public sealed class NativeRendererException : Exception
{
    public NativeRendererException(
        NativeRendererStatus status,
        string message)
        : base(message)
    {
        Status = status;
    }

    public NativeRendererStatus Status { get; }
}
