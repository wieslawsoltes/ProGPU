using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using Silk.NET.Windowing;
using ProGPU.Windowing.Abstractions;
using WgpuAdapter = Silk.NET.WebGPU.Adapter;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace ProGPU.Backend;

public enum ShaderModuleVerificationStatus
{
    Verified,
    Unavailable,
    Invalid
}

public enum WgpuBackendKind
{
    SilkNative,
    BrowserWebGpu,
    DawnNative
}

public unsafe partial class WgpuContext : IDisposable
{
    public const ulong DefaultMaxBufferSize = 256UL * 1024UL * 1024UL;
    // Device polling can materialize internal Metal signal/transition command
    // buffers even when the renderer has no callbacks to service. Keep progress
    // bounded without injecting that work into every retained frame.
    private const int QueuePollSubmissionInterval = 8;
    private const int DefaultMaximumDeferredQueueSubmissions = 64;
    private SharedDeviceLifetime? _sharedDeviceLifetime;
    private CocoaOwnedPopupSurface.RenderLease? _ownedPopupSurfaceLease;
    private IWebGpuExternalDeviceLifetime? _externalDeviceLifetime;
    private WgpuDeviceResourceDomain? _deviceResourceDomain;
    public WebGPU Wgpu { get; private set; } = null!;
    public IWebGpuApi Api { get; private set; } = null!;
    public WgpuBackendKind BackendKind { get; private set; } = WgpuBackendKind.SilkNative;
    public Instance* Instance { get; private set; } = null;
    public WgpuAdapter* Adapter { get; private set; } = null;
    public Device* Device { get; private set; } = null;
    public Queue* Queue { get; private set; } = null;
    public Surface* Surface { get; private set; } = null;
    public TextureFormat SwapChainFormat { get; private set; } = TextureFormat.Bgra8Unorm;
    public uint MaxSampledTexturesPerShaderStage { get; private set; } = 16;
    public uint MaxSamplersPerShaderStage { get; private set; } = 16;
    public uint MaxBindGroups { get; private set; } = 4;
    public ulong MaxBufferSize { get; private set; } = DefaultMaxBufferSize;
    private WgpuComputeLimits _computeLimits;
    /// <summary>Borrowed hosts supply the actual device snapshot at construction; owned devices query it directly.</summary>
    public WgpuComputeLimits ComputeLimits { get => _computeLimits; init => _computeLimits = value; }
    private GpuHitTestExecutionPreference _hitTestExecutionPreference = GpuHitTestExecutionPolicy.ReadEnvironmentPreference();
    public GpuHitTestExecutionPreference HitTestExecutionPreference { get => _hitTestExecutionPreference; init => _hitTestExecutionPreference = value; }
    public GpuHitTestExecutionPreference HitTestExecutionPath => GpuHitTestExecutionPolicy.Resolve(
        _hitTestExecutionPreference, AdapterBackendType, SelectedDx12ShaderCompiler);
    public bool SupportsReadOnlyAndReadWriteStorageTextures { get; private set; }
    public bool SupportsTextureFormatsTier1 { get; private set; }
    public bool SupportsTimestampQuery { get; private set; }
    public float TimestampPeriodNanoseconds { get; private set; } = 1.0f;
    private IWebGpuApi? _rawApi;
    public FrameGraphProfiler? FrameProfiler { get; private set; }

    /// <summary>
    /// Attaches a <see cref="FrameGraphProfiler"/> directly over this context's batched
    /// <see cref="IWebGpuApi"/> command stream. Passing <c>null</c> restores the direct unwrapped API.
    /// </summary>
    public void AttachFrameProfiler(FrameGraphProfiler? profiler)
    {
        lock (RenderLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);

            if (profiler == null)
            {
                if (_rawApi != null)
                {
                    Api = _rawApi;
                }
                FrameProfiler = null;
                return;
            }

            IWebGpuApi baseApi = _rawApi ?? Api
                ?? throw new InvalidOperationException("Cannot attach a FrameGraphProfiler before WgpuContext is initialized.");

            if (ReferenceEquals(FrameProfiler, profiler))
            {
                return;
            }

            IWebGpuApi decorated = profiler.CreateApiDecorator(baseApi, Device, SupportsTimestampQuery, TimestampPeriodNanoseconds);
            _rawApi = baseApi;
            FrameProfiler = profiler;
            Api = decorated;
        }
    }

    public void DetachFrameProfiler()
    {
        lock (RenderLock)
        {
            if (_rawApi != null)
            {
                Api = _rawApi;
            }
            FrameProfiler = null;
        }
    }

    /// <summary>
    /// Updates timestamp query capability and hardware tick period metadata for external/Dawn/browser providers.
    /// </summary>
    public void SetTimestampCapabilities(bool supported, float periodNanoseconds = 1.0f)
    {
        lock (RenderLock)
        {
            SupportsTimestampQuery = supported;
            TimestampPeriodNanoseconds =
                (float.IsFinite(periodNanoseconds) && periodNanoseconds > 0f) ? periodNanoseconds : 1.0f;
        }
    }
    public BackendType AdapterBackendType { get; private set; } = BackendType.Undefined;
    public string AdapterName { get; private set; } = string.Empty;
    /// <summary>Explicitly requires a WebGPU fallback adapter; false preserves high-performance selection.</summary>
    public bool ForceFallbackAdapter { get; init; }
    /// <summary>Controls software CPU driver selection (Auto, PreferVrooom, PreferLavapipe, DisallowSoftware).</summary>
    public WgpuSoftwareDriverPreference SoftwareDriverPreference { get; init; } =
        WgpuAdapterSelectionPolicy.ReadSoftwareDriverPreferenceFromEnvironment();
    /// <summary>Gets whether the active adapter is a CPU software rasterizer.</summary>
    public bool IsSoftwareAdapter => AdapterSelectionDiagnostics.IsSoftwareAdapter;
    /// <summary>Gets the software telemetry tag for the active adapter, or empty for hardware GPUs.</summary>
    public string SoftwareTelemetryTag => AdapterSelectionDiagnostics.SoftwareTelemetryTag;
    /// <summary>Gets whether the active adapter is admissible for hardware-only qualification gates.</summary>
    public bool IsHardwareQualificationAdmissible => AdapterSelectionDiagnostics.IsHardwareQualified;
    /// <summary>Immutable native instance backend selection; shared surfaces must match their owner.</summary>
    public WgpuNativeBackendOptions NativeBackendOptions { get; init; } = WgpuNativeBackendOptions.FromEnvironment();
    /// <summary>Immutable before native instance creation; automatic retains the backend default.</summary>
    public WgpuDx12CompilerOptions Dx12CompilerOptions { get; init; } = WgpuDx12CompilerOptions.FromEnvironment();
    /// <summary>The compiler of the initialized owned D3D12 device; null for uninitialized or external devices.</summary>
    public WgpuDx12ShaderCompiler? SelectedDx12ShaderCompiler { get; private set; }
    private WgpuDx12CompilerPaths? _dx12CompilerPaths;
    /// <summary>The explicit DXC library path, when that compiler was admitted.</summary>
    public string? Dx12CompilerLibraryPath => _dx12CompilerPaths?.Compiler;
    /// <summary>Configure before device creation; retained vertices keep the resolved path.</summary>
    public GpuImageSamplingPreference ImageSamplingPreference { get; init; } =
        GpuImageSamplingPolicy.ReadEnvironmentPreference();
    public GpuImageSamplingPath ImageSamplingPath => GpuImageSamplingPolicy.Resolve(
        ImageSamplingPreference, AdapterBackendType, AdapterName);
    /// <summary>
    /// Gets or sets the requested compute execution policy. Set this before
    /// constructing workload-owned GPU resources.
    /// </summary>
    public GpuComputeExecutionPreference ComputeExecutionPreference { get; set; } =
        GpuComputeExecutionPolicy.ReadEnvironmentPreference();
    /// <summary>Gets the resolved glyph coverage implementation.</summary>
    public GpuComputeExecutionPath GlyphRasterizationPath =>
        GpuComputeExecutionPolicy.ResolveGlyphRasterization(
            ComputeExecutionPreference,
            AdapterBackendType,
            AdapterName);
    /// <summary>
    /// Gets whether glyph coverage must avoid the adapter's compute shader.
    /// </summary>
    public bool RequiresGlyphComputeFallback =>
        GlyphRasterizationPath != GpuComputeExecutionPath.NativeCompute;
    public WgpuAdapterSelectionDiagnostics AdapterSelectionDiagnostics { get; private set; } =
        WgpuAdapterSelectionDiagnostics.Unknown;
    public IProGpuExternalTextureImporter?
        ExternalTextureImporter { get; private set; }
    internal WgpuDeviceResourceDomain DeviceResourceDomain =>
        _deviceResourceDomain ??
        throw new InvalidOperationException(
            "The WebGPU device resource domain is not initialized.");
    /// <summary>
    /// Gets the initialized device's immutable ownership identity. Resources may
    /// retain this lightweight token for retirement after a surface is disposed.
    /// The token itself never extends native device lifetime.
    /// </summary>
    public WgpuDeviceIdentity DeviceIdentity => DeviceResourceDomain.Identity;

    /// <summary>
    /// Queries the exact live device's cache-raster texture limits. The existing
    /// device identity and lifetime remain authoritative; no guessed adapter,
    /// requested-device or external-host defaults are returned. Unknown external
    /// providers return false without changing their initialization contract.
    /// </summary>
    public bool TryGetCacheRasterLimits(out uint maximumTextureWidth, out uint maximumTextureHeight)
    {
        maximumTextureWidth = maximumTextureHeight = 0;
        lock (RenderLock)
        {
            if (!IsInitialized || Api is not IWebGpuTextureLimitsSource source)
                return false;
            Device* selectedDevice = Device;
            var selectedDomain = _deviceResourceDomain;
            if (!source.TryGetTextureLimits(selectedDevice, out uint width, out uint height) ||
                width == 0 || height == 0 || !IsInitialized || Device != selectedDevice ||
                !ReferenceEquals(selectedDomain, _deviceResourceDomain))
                return false;
            maximumTextureWidth = width;
            maximumTextureHeight = height;
            return true;
        }
    }

    public int CachedDeviceShaderModuleCount =>
        _deviceResourceDomain?.ShaderModuleCount ?? 0;
    public int CachedDeviceBindGroupLayoutCount =>
        _deviceResourceDomain?.BindGroupLayoutCount ?? 0;
    public int CachedDevicePipelineLayoutCount =>
        _deviceResourceDomain?.PipelineLayoutCount ?? 0;
    public int CachedDeviceRenderPipelineCount =>
        _deviceResourceDomain?.RenderPipelineCount ?? 0;
    public int CachedDeviceComputePipelineCount =>
        _deviceResourceDomain?.ComputePipelineCount ?? 0;
    public ulong SurfaceConfigurationCount { get; private set; }
    public double SurfaceConfigurationTimeMs { get; private set; }
    public double MaximumSurfaceConfigurationTimeMs { get; private set; }
    public uint DesiredMaximumFrameLatency { get; set; } =
        OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? 1u : 2u;

    public static event Action<ErrorType, string>? OnWebGpuError;
    public static event Action<DeviceLostReason, string>? OnWebGpuDeviceLost;
    private static long s_deviceLossGeneration;
    private readonly long _deviceLossGeneration =
        Volatile.Read(ref s_deviceLossGeneration);
    private WgpuDeviceLossState _deviceLossState = new();

    public static void RaiseWebGpuError(ErrorType type, string message)
    {
        OnWebGpuError?.Invoke(type, message);
    }

    /// <summary>
    /// Reports an unusable WebGPU device to every typed host sharing ProGPU's
    /// process-wide renderer. Device destruction is an expected ownership
    /// transition and is intentionally not reported as a loss.
    /// </summary>
    public static void RaiseWebGpuDeviceLost(
        DeviceLostReason reason,
        string message)
    {
        if (reason == DeviceLostReason.Destroyed)
        {
            return;
        }

        Interlocked.Increment(ref s_deviceLossGeneration);
        OnWebGpuDeviceLost?.Invoke(reason, message);
    }

    /// <summary>
    /// Marks this context's exact WebGPU device domain as terminally lost.
    /// Every surface context sharing the device observes the same state, while
    /// independent devices remain usable.
    /// </summary>
    public void ReportDeviceLost(
        DeviceLostReason reason,
        string message)
    {
        if (reason == DeviceLostReason.Destroyed ||
            !_deviceLossState.TryMarkLost(reason, message))
        {
            return;
        }

        OnWebGpuDeviceLost?.Invoke(reason, message);
    }

    /// <summary>
    /// Gets whether a device-loss notification occurred after this context
    /// was created. The value is lock-free and safe to query from Avalonia's
    /// UI and render threads.
    /// </summary>
    public bool IsDeviceLost =>
        _deviceLossState.IsLost ||
        _deviceLossGeneration !=
            Volatile.Read(ref s_deviceLossGeneration);

    private PfnErrorCallback _errorCallback;
    private nint _devicePollAddress;
    private nint _generateReportAddress;

    private static readonly object s_silkNativeRenderLock = new();

    /// <summary>
    /// Serializes command recording, queue submission, resource destruction,
    /// and device polling within the active WebGPU synchronization domain.
    /// </summary>
    /// <remarks>
    /// Current wgpu-native instances share an internal process-wide resource
    /// lock graph, so independently created Silk-native devices use one lock.
    /// Browser and externally owned native devices receive independent locks;
    /// shared-device initialization replaces the field with the owner's lock.
    /// The field remains public for binary compatibility.
    /// </remarks>
    public object RenderLock = s_silkNativeRenderLock;
    public readonly object DisposalLock = new();
    public readonly List<IntPtr> PendingBuffers = new();
    public readonly List<IntPtr> PendingTextures = new();
    public readonly List<IntPtr> PendingTextureViews = new();
    public readonly List<IntPtr> PendingBindGroups = new();
    public readonly List<IntPtr> PendingBindGroupLayouts = new();
    public readonly List<IntPtr> PendingPipelineLayouts = new();
    public readonly List<IntPtr> PendingRenderPipelines = new();
    public readonly List<IntPtr> PendingComputePipelines = new();
    public readonly List<IntPtr> PendingSamplers = new();
    public readonly List<IntPtr> PendingShaderModules = new();
    public readonly List<IDisposable> PendingExternalTextureOwners =
        new();
    private readonly List<RenderPipelineCache> _pendingPipelineCacheOwners = new();
    private bool _closingPipelineCacheRetirement;
    private readonly HashSet<IntPtr> _pendingSnapshotSeen = new();
    private long _queueSubmissionCount;
    private long _drainedQueueSubmissionCount;
    private long _polledQueueSubmissionCount;
    private long _textureContentVersion;
    private int _maximumDeferredQueueSubmissions =
        DefaultMaximumDeferredQueueSubmissions;

    /// <summary>
    /// Gets or sets the maximum number of queue submissions that may remain
    /// deferred before resource cleanup forces a blocking device drain.
    /// </summary>
    /// <remarks>
    /// Completed work is retired by non-blocking device polling. This bound is
    /// a safety valve for hosts that can submit work faster than the GPU can
    /// retire it; hosts with an explicit frame-latency policy may select a
    /// larger bounded window to avoid unnecessary CPU/GPU serialization.
    /// </remarks>
    public int MaximumDeferredQueueSubmissions
    {
        get => Volatile.Read(
            ref _maximumDeferredQueueSubmissions);
        set
        {
            if (value < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(value),
                    value,
                    "The deferred queue submission bound must be positive.");
            }

            Volatile.Write(
                ref _maximumDeferredQueueSubmissions,
                value);
        }
    }

    /// <summary>
    /// Gets a context-wide version that advances whenever an owned texture's
    /// content or native view identity changes.
    /// </summary>
    /// <remarks>
    /// Retained hosts can capture this value after rendering and require an
    /// exact match before reusing an already populated output target. Changes
    /// to unrelated textures may conservatively invalidate that reuse.
    /// </remarks>
    public long TextureContentVersion =>
        Volatile.Read(ref _textureContentVersion);

    internal void NotifyTextureContentChanged() =>
        Interlocked.Increment(ref _textureContentVersion);

    internal void ThrowIfDeviceLost()
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (IsDeviceLost)
        {
            throw new WgpuDeviceLostException(
                "Cannot use buffers on a lost WebGPU device.");
        }
    }

    internal WgpuBuffer* CreateBuffer(BufferDescriptor* descriptor)
    {
        lock (RenderLock)
        {
            ThrowIfDeviceLost();
            WgpuBuffer* buffer = Api.DeviceCreateBuffer(Device, descriptor);
            // wgpu-native can return a non-null error buffer while its error
            // callback marks this device lost. Never publish that handle as a
            // usable (or mapped-at-creation) buffer. Release only our reference;
            // mapping, unmapping or destroying the error resource is unsafe.
            if (IsDeviceLost)
            {
                if (buffer != null)
                {
                    Api.BufferRelease(buffer);
                }
                ThrowIfDeviceLost();
            }
            return buffer;
        }
    }

    public void Submit(
        nuint commandCount,
        CommandBuffer** commandBuffers)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        if (commandCount == 0)
        {
            return;
        }
        if (commandBuffers == null)
        {
            throw new ArgumentNullException(nameof(commandBuffers));
        }

        lock (RenderLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (IsDeviceLost)
            {
                throw new WgpuDeviceLostException(
                    "Cannot submit commands to a lost WebGPU device.");
            }
            Api.QueueSubmit(Queue, commandCount, commandBuffers);
            Interlocked.Increment(ref _queueSubmissionCount);
        }
    }

    public void QueueBufferDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingBuffers.Add(ptr);
        }
    }

    public void QueueTextureDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingTextures.Add(ptr);
        }
    }

    public void QueueTextureViewDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingTextureViews.Add(ptr);
        }
    }

    public void QueueBindGroupDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingBindGroups.Add(ptr);
        }
    }

    public void QueueBindGroupLayoutDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingBindGroupLayouts.Add(ptr);
        }
    }

    public void QueuePipelineLayoutDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingPipelineLayouts.Add(ptr);
        }
    }

    public void QueueRenderPipelineDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingRenderPipelines.Add(ptr);
        }
    }

    public void QueueComputePipelineDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingComputePipelines.Add(ptr);
        }
    }

    public void QueueSamplerDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingSamplers.Add(ptr);
        }
    }

    public void QueueShaderModuleDisposal(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero) return;
        lock (DisposalLock)
        {
            PendingShaderModules.Add(ptr);
        }
    }

    public void QueueExternalTextureOwnerDisposal(
        IDisposable owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (DisposalLock)
        {
            PendingExternalTextureOwners.Add(owner);
        }
    }

    internal void QueuePipelineCacheDisposal(RenderPipelineCache owner)
    {
        lock (DisposalLock)
        {
            // Once shutdown closes the drain, the device domain itself owns
            // final release of its remaining cached native handles.
            if (!_closingPipelineCacheRetirement && !_isDisposed)
                _pendingPipelineCacheOwners.Add(owner);
        }
    }

    public void SetExternalTextureImporter(
        IProGpuExternalTextureImporter? importer)
    {
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        ExternalTextureImporter = importer;
    }

    public bool TryImportExternalTexture(
        in ProGpuExternalTextureDescriptor descriptor,
        IDisposable nativeOwner,
        out GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(nativeOwner);
        IProGpuExternalTextureImporter? importer =
            ExternalTextureImporter;
        if (importer is null)
        {
            texture = null!;
            return false;
        }
        return importer.TryImportExternalTexture(
            this,
            in descriptor,
            nativeOwner,
            out texture);
    }

    public void CleanupPendingResources()
    {
        if (_isDisposed) return;

        lock (RenderLock)
        {
            if (_isDisposed) return;

            RenderPipelineCache[]? pipelineCacheOwners = null;
            lock (DisposalLock)
            {
                if (_pendingPipelineCacheOwners.Count != 0)
                {
                    pipelineCacheOwners = _pendingPipelineCacheOwners.ToArray();
                    _pendingPipelineCacheOwners.Clear();
                }
            }
            // Release cache references before taking the native-handle snapshots,
            // so this same drain also releases the handles they enqueue.
            if (pipelineCacheOwners is not null)
                for (int i = 0; i < pipelineCacheOwners.Length; i++)
                {
                    try { pipelineCacheOwners[i].Dispose(); }
                    catch
                    {
                        // Keep the exact failed and unattempted owners available
                        // to the next explicit drain, including a shutdown retry.
                        lock (DisposalLock)
                            for (int remaining = i; remaining < pipelineCacheOwners.Length; remaining++)
                                _pendingPipelineCacheOwners.Add(pipelineCacheOwners[remaining]);
                        throw;
                    }
                }

            PooledResourcePointerSnapshot buffers = default;
            PooledResourcePointerSnapshot textures = default;
            PooledResourcePointerSnapshot views = default;
            PooledResourcePointerSnapshot bindGroups = default;
            PooledResourcePointerSnapshot layouts = default;
            PooledResourcePointerSnapshot pipeLayouts = default;
            PooledResourcePointerSnapshot renderPipes = default;
            PooledResourcePointerSnapshot computePipes = default;
            PooledResourcePointerSnapshot samplers = default;
            PooledResourcePointerSnapshot shaders = default;
            IDisposable[]? externalTextureOwners = null;

            try
            {
                lock (DisposalLock)
                {
                    buffers = SnapshotPendingResourcePointers(PendingBuffers);
                    PendingBuffers.Clear();

                    textures = SnapshotPendingResourcePointers(PendingTextures);
                    PendingTextures.Clear();

                    views = SnapshotPendingResourcePointers(PendingTextureViews);
                    PendingTextureViews.Clear();

                    bindGroups = SnapshotPendingResourcePointers(PendingBindGroups);
                    PendingBindGroups.Clear();

                    layouts = SnapshotPendingResourcePointers(PendingBindGroupLayouts);
                    PendingBindGroupLayouts.Clear();

                    pipeLayouts = SnapshotPendingResourcePointers(PendingPipelineLayouts);
                    PendingPipelineLayouts.Clear();

                    renderPipes = SnapshotPendingResourcePointers(PendingRenderPipelines);
                    PendingRenderPipelines.Clear();

                    computePipes = SnapshotPendingResourcePointers(PendingComputePipelines);
                    PendingComputePipelines.Clear();

                    samplers = SnapshotPendingResourcePointers(PendingSamplers);
                    PendingSamplers.Clear();

                    shaders = SnapshotPendingResourcePointers(PendingShaderModules);
                    PendingShaderModules.Clear();

                    if (PendingExternalTextureOwners.Count > 0)
                    {
                        externalTextureOwners =
                            PendingExternalTextureOwners.ToArray();
                        PendingExternalTextureOwners.Clear();
                    }
                }

                // WebGPU command buffers retain ordinary referenced resources
                // until submitted work completes, so dropping the application's
                // native handle references must not serialize every frame on the
                // device queue. A periodic non-blocking poll retires completed
                // work, and a fixed submission bound forces a full drain so
                // native command/resource residency cannot grow with frame
                // count. Imported external storage is different: its
                // platform owner sits outside WebGPU's reference graph and must
                // remain alive until all previously submitted use has completed.
                var submittedQueueWork =
                    Volatile.Read(ref _queueSubmissionCount);
                var drainedQueueWork =
                    Volatile.Read(ref _drainedQueueSubmissionCount);
                var deferredQueueSubmissions =
                    submittedQueueWork - drainedQueueWork;
                if (externalTextureOwners is not null ||
                    deferredQueueSubmissions >=
                    MaximumDeferredQueueSubmissions)
                {
                    WaitIdle();
                    Volatile.Write(
                        ref _drainedQueueSubmissionCount,
                        submittedQueueWork);
                    Volatile.Write(
                        ref _polledQueueSubmissionCount,
                        submittedQueueWork);
                }
                else if (submittedQueueWork -
                         Volatile.Read(ref _polledQueueSubmissionCount) >=
                         QueuePollSubmissionInterval)
                {
                    PollDevice(wait: false);
                    Volatile.Write(
                        ref _polledQueueSubmissionCount,
                        submittedQueueWork);
                }

                // Release dependants before their immutable ABI objects. This
                // mirrors device-domain disposal and keeps owner-first popup
                // teardown deterministic even when all resources become
                // unreferenced in the same cleanup batch.
                ReleaseBindGroups(bindGroups.Span);
                ReleaseRenderPipelines(renderPipes.Span);
                ReleaseComputePipelines(computePipes.Span);
                ReleasePipelineLayouts(pipeLayouts.Span);
                ReleaseBindGroupLayouts(layouts.Span);
                ReleaseTextureViews(views.Span);
                DisposeExternalTextureOwners(
                    externalTextureOwners);
                ReleaseTextures(textures.Span);
                ReleaseBuffers(buffers.Span);
                ReleaseSamplers(samplers.Span);
                ReleaseShaderModules(shaders.Span);
            }
            finally
            {
                buffers.Dispose();
                textures.Dispose();
                views.Dispose();
                bindGroups.Dispose();
                layouts.Dispose();
                pipeLayouts.Dispose();
                renderPipes.Dispose();
                computePipes.Dispose();
                samplers.Dispose();
                shaders.Dispose();
            }
        }
    }

    private static void DisposeExternalTextureOwners(
        IDisposable[]? owners)
    {
        if (owners is null)
        {
            return;
        }
        for (int index = 0; index < owners.Length; index++)
        {
            try
            {
                owners[index].Dispose();
            }
            catch
            {
                // Resource cleanup must continue for the remaining native
                // handles. Platform providers report operational failures
                // before ownership reaches this deferred release boundary.
            }
        }
    }

    private PooledResourcePointerSnapshot SnapshotPendingResourcePointers(List<IntPtr> pending)
    {
        var pendingCount = pending.Count;
        if (pendingCount == 0)
        {
            return default;
        }

        var snapshot = ArrayPool<IntPtr>.Shared.Rent(pendingCount);
        var count = 0;
        _pendingSnapshotSeen.Clear();
        for (var pendingIndex = 0; pendingIndex < pendingCount; pendingIndex++)
        {
            var ptr = pending[pendingIndex];
            if (ptr != IntPtr.Zero && _pendingSnapshotSeen.Add(ptr))
            {
                snapshot[count++] = ptr;
            }
        }

        _pendingSnapshotSeen.Clear();
        if (count == 0)
        {
            ArrayPool<IntPtr>.Shared.Return(snapshot);
            return default;
        }

        return new PooledResourcePointerSnapshot(snapshot, count);
    }

    private void ReleaseBindGroups(ReadOnlySpan<IntPtr> bindGroups)
    {
        for (var index = 0; index < bindGroups.Length; index++)
        {
            Api.BindGroupRelease((BindGroup*)bindGroups[index]);
        }
    }

    private void ReleaseTextureViews(ReadOnlySpan<IntPtr> views)
    {
        for (var index = 0; index < views.Length; index++)
        {
            Api.TextureViewRelease((TextureView*)views[index]);
        }
    }

    private void ReleaseTextures(ReadOnlySpan<IntPtr> textures)
    {
        for (var index = 0; index < textures.Length; index++)
        {
            // Release ownership without destroying; bind groups/views may still keep
            // the texture alive until the backend has drained all references.
            Api.TextureRelease((Texture*)textures[index]);
        }
    }

    private void ReleaseBuffers(ReadOnlySpan<IntPtr> buffers)
    {
        for (var index = 0; index < buffers.Length; index++)
        {
            var buffer = (Silk.NET.WebGPU.Buffer*)buffers[index];
            Api.BufferDestroy(buffer);
            Api.BufferRelease(buffer);
        }
    }

    private void ReleaseBindGroupLayouts(ReadOnlySpan<IntPtr> layouts)
    {
        for (var index = 0; index < layouts.Length; index++)
        {
            Api.BindGroupLayoutRelease((BindGroupLayout*)layouts[index]);
        }
    }

    private void ReleasePipelineLayouts(ReadOnlySpan<IntPtr> pipeLayouts)
    {
        for (var index = 0; index < pipeLayouts.Length; index++)
        {
            Api.PipelineLayoutRelease((PipelineLayout*)pipeLayouts[index]);
        }
    }

    private void ReleaseRenderPipelines(ReadOnlySpan<IntPtr> renderPipelines)
    {
        for (var index = 0; index < renderPipelines.Length; index++)
        {
            Api.RenderPipelineRelease((RenderPipeline*)renderPipelines[index]);
        }
    }

    private void ReleaseComputePipelines(ReadOnlySpan<IntPtr> computePipelines)
    {
        for (var index = 0; index < computePipelines.Length; index++)
        {
            Api.ComputePipelineRelease((ComputePipeline*)computePipelines[index]);
        }
    }

    private void ReleaseSamplers(ReadOnlySpan<IntPtr> samplers)
    {
        for (var index = 0; index < samplers.Length; index++)
        {
            Api.SamplerRelease((Sampler*)samplers[index]);
        }
    }

    private void ReleaseShaderModules(ReadOnlySpan<IntPtr> shaders)
    {
        for (var index = 0; index < shaders.Length; index++)
        {
            Api.ShaderModuleRelease((ShaderModule*)shaders[index]);
        }
    }

    private readonly struct PooledResourcePointerSnapshot(IntPtr[]? buffer, int length) : IDisposable
    {
        public int Length => length;

        public ReadOnlySpan<IntPtr> Span => buffer is null
            ? ReadOnlySpan<IntPtr>.Empty
            : buffer.AsSpan(0, length);

        public void Dispose()
        {
            if (buffer is not null)
            {
                ArrayPool<IntPtr>.Shared.Return(buffer);
            }
        }
    }
    
    private bool _isDisposed;
    public bool IsDisposed => _isDisposed;
    public bool IsInitialized =>
        !_isDisposed &&
        !IsDeviceLost &&
        Api != null &&
        Device != null &&
        Queue != null &&
        BackendKind switch
        {
            WgpuBackendKind.BrowserWebGpu => Surface != null,
            WgpuBackendKind.DawnNative =>
                _externalDeviceLifetime is not null,
            _ => Wgpu != null && Instance != null && Adapter != null
        };
    private uint _lastWidth = 1;
    private uint _lastHeight = 1;
    private bool _isSurfaceConfigured;
    private bool _hasSurfaceConfigurationCapabilities;
    private TextureFormat _cachedSurfaceFormat;
    private CompositeAlphaMode _cachedCompositeAlphaMode;
    private PresentMode _cachedVsyncPresentMode;
    private PresentMode _cachedUncappedPresentMode;
    private PresentMode? _configuredPresentMode;
    private bool _vsync = false;
    private bool _surfaceCopiesRequested;

    /// <summary>
    /// True when <see cref="RequestSurfaceCopies"/> succeeded and swapchain
    /// surfaces are configured with <see cref="TextureUsage.CopyDst"/>.
    /// </summary>
    public bool SurfaceCopiesEnabled =>
        !_isDisposed &&
        !IsDeviceLost &&
        _surfaceCopiesRequested &&
        CanConfigureSurfaceCopyDst(BackendKind, AdapterBackendType);

    internal static bool CanConfigureSurfaceCopyDst(
        WgpuBackendKind backendKind,
        BackendType adapterBackendType) =>
        backendKind == WgpuBackendKind.SilkNative &&
        adapterBackendType is BackendType.Metal or BackendType.Vulkan or BackendType.D3D12;

    /// <summary>
    /// Requests that the window presentation surface include
    /// <see cref="TextureUsage.CopyDst"/> so a host can copy a retained
    /// offscreen frame directly to the surface. Returns <see langword="false"/>
    /// when the active backend or adapter cannot support surface copy
    /// destinations.
    /// </summary>
    public bool RequestSurfaceCopies()
    {
        if (_isDisposed || IsDeviceLost)
        {
            return false;
        }

        lock (RenderLock)
        {
            if (_isDisposed || IsDeviceLost || !CanConfigureSurfaceCopyDst(BackendKind, AdapterBackendType))
            {
                return false;
            }

            if (_surfaceCopiesRequested && (Surface == null || _isSurfaceConfigured))
            {
                return true;
            }

            _surfaceCopiesRequested = true;
            if (Surface != null && Device != null && _isSurfaceConfigured)
            {
                if (!TryConfigureSwapChainCore(_lastWidth, _lastHeight, refreshCapabilities: false, waitForCompletion: true))
                {
                    _surfaceCopiesRequested = false;
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// The mode selected by the current configured surface owner, or null when
    /// unconfigured or when the provider does not report its presentation policy.
    /// A VSync request alone does not establish a configured presentation mode.
    /// </summary>
    public PresentMode? ConfiguredPresentMode =>
        _isSurfaceConfigured && !IsDeviceLost && !_isDisposed
            ? _configuredPresentMode
            : null;

    public bool VSync
    {
        get => _vsync;
        set
        {
            if (_vsync != value)
            {
                _vsync = value;
                if (Surface != null)
                {
                    ConfigureSwapChain(_lastWidth, _lastHeight);
                }
            }
        }
    }

    private static readonly List<WgpuContext> _activeContexts = new();

    public static event Action<WgpuContext>? Disposing;

    public static IReadOnlyList<WgpuContext> ActiveContexts
    {
        get
        {
            lock (_activeContexts)
            {
                return _activeContexts.ToArray();
            }
        }
    }

    public static bool TryGetFirstActiveContext([NotNullWhen(true)] out WgpuContext? context)
    {
        lock (_activeContexts)
        {
            for (var i = 0; i < _activeContexts.Count; i++)
            {
                var active = _activeContexts[i];
                if (active.IsInitialized)
                {
                    context = active;
                    return true;
                }
            }
        }

        context = null;
        return false;
    }

    public static unsafe bool TryGetActiveContextForSurface(
        IntPtr surfaceHandle,
        [NotNullWhen(true)] out WgpuContext? context)
    {
        if (surfaceHandle != IntPtr.Zero)
        {
            lock (_activeContexts)
            {
                for (var i = 0; i < _activeContexts.Count; i++)
                {
                    var active = _activeContexts[i];
                    if (!active.IsDisposed &&
                        (IntPtr)active.Surface == surfaceHandle)
                    {
                        context = active;
                        return true;
                    }
                }
            }
        }

        context = null;
        return false;
    }

    [ThreadStatic]
    private static WgpuContext? _current;

    public static WgpuContext? Current
    {
        get => _current;
        set => _current = value;
    }

    public static CurrentContextScope PushCurrent(WgpuContext? context)
    {
        return new CurrentContextScope(context);
    }

    public readonly struct CurrentContextScope : IDisposable
    {
        private readonly WgpuContext? _previous;

        internal CurrentContextScope(WgpuContext? context)
        {
            _previous = Current;
            Current = context;
        }

        public void Dispose()
        {
            Current = _previous;
        }
    }

    private IWindow? _window;
    public IWindow? Window => _window;



    public void Initialize(IWindow? window)
    {
        InitializeNative(window, null, null, 0, 0);
    }

    /// <summary>
    /// Initializes WebGPU directly against an Apple <c>CAMetalLayer</c>.
    /// The layer is borrowed for the lifetime of the context and remains owned by UIKit.
    /// </summary>
    public void InitializeMetalLayer(nint metalLayer, uint framebufferWidth, uint framebufferHeight)
    {
        if (metalLayer == 0)
            throw new ArgumentException("A valid CAMetalLayer handle is required.", nameof(metalLayer));

        InitializeNative(
            window: null,
            metalLayer: (void*)metalLayer,
            androidNativeWindow: null,
            framebufferWidth: Math.Max(1u, framebufferWidth),
            framebufferHeight: Math.Max(1u, framebufferHeight));
    }

    /// <summary>
    /// Initializes WebGPU directly against an Android <c>ANativeWindow</c>.
    /// The caller retains ownership and must keep the native window acquired until this
    /// context has been disposed.
    /// </summary>
    public void InitializeAndroidNativeWindow(nint nativeWindow, uint framebufferWidth, uint framebufferHeight)
    {
        if (nativeWindow == 0)
            throw new ArgumentException("A valid ANativeWindow pointer is required.", nameof(nativeWindow));

        InitializeNative(
            window: null,
            metalLayer: null,
            androidNativeWindow: (void*)nativeWindow,
            framebufferWidth: Math.Max(1u, framebufferWidth),
            framebufferHeight: Math.Max(1u, framebufferHeight));
    }

    private void InitializeNative(
        IWindow? window,
        void* metalLayer,
        void* androidNativeWindow,
        uint framebufferWidth,
        uint framebufferHeight,
        ProGpuSurfaceHandle? surfaceHandle = null)
    {
        lock (RenderLock)
        {
            InitializeNativeCore(
                window,
                metalLayer,
                androidNativeWindow,
                framebufferWidth,
                framebufferHeight,
                surfaceHandle);
        }
    }

    private void InitializeNativeCore(
        IWindow? window,
        void* metalLayer,
        void* androidNativeWindow,
        uint framebufferWidth,
        uint framebufferHeight,
        ProGpuSurfaceHandle? surfaceHandle = null)
    {
        string logPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ProGPU_test_run.log");
        void SafeLog(string msg)
        {
            try
            {
                System.IO.File.AppendAllText(logPath, msg);
            }
            catch
            {
                // Ignore log failures
            }
        }

        SafeLog($"[WGPUCONTEXT] Initialize started, window exists={window != null}, surfaceHandle={surfaceHandle?.Kind}\n");
        ArgumentNullException.ThrowIfNull(Dx12CompilerOptions);
        Dx12CompilerOptions.ValidateOwnership(OperatingSystem.IsWindows());
        ArgumentNullException.ThrowIfNull(NativeBackendOptions);
        uint instanceBackends = NativeBackendOptions.ResolveInstanceBackends(
            OperatingSystem.IsWindows(), OperatingSystem.IsAndroid(), OperatingSystem.IsIOS(),
            Dx12CompilerOptions.Preference);
        _window = window;
        Wgpu = CreateNativeWebGpuApi();
        Api = new SilkWebGpuApi(Wgpu, RenderLock);

        WgpuDx12CompilerPaths? compilerPaths = null;
        if (Dx12CompilerOptions.Preference == WgpuDx12ShaderCompiler.Dxc)
        {
            // Resolve the same process-retained library used by all Silk/native commands.
            // Identify its actual loaded path, not a candidate filename that the OS may redirect.
            _ = ResolveDesktopWebGpuSymbol("wgpuCreateInstance");
            compilerPaths = WgpuDx12CompilerArtifact.Validate(
                WgpuDx12CompilerArtifact.GetLoadedLibraryPath(s_desktopWebGpuLibrary),
                Dx12CompilerOptions.LibraryDirectory,
                RuntimeInformation.ProcessArchitecture);
        }
        byte[]? compilerPath = compilerPaths?.CompilerUtf8;
        byte[]? validatorPath = compilerPaths?.ValidatorUtf8;

        // 1. Create WebGPU Instance (isolated per context)
        SafeLog("[WGPUCONTEXT] Creating WebGPU Instance\n");
        fixed (byte* dxcPath = compilerPath)
        fixed (byte* dxilPath = validatorPath)
        {
            var instanceExtras = CreateNativeInstanceExtras(instanceBackends, Dx12CompilerOptions.Preference, dxcPath, dxilPath);
            var instanceDesc = new InstanceDescriptor
            {
                NextInChain = instanceExtras.Chain.SType == 0 ? null : &instanceExtras.Chain
            };
            if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid() &&
                WgpuXlibInstance.IncludesGl(instanceBackends) && window?.Native?.X11 is { } xlib)
            {
                if (!CanCreateNativeSurface(window) ||
                    !X11NativeWindowPlatform.TryGetSourceScreen(xlib.Display, xlib.Window, out int screen))
                    throw new InvalidOperationException("A live owned source Xlib window is required before GL instance creation.");
                Instance = WgpuXlibInstance.Create(&instanceDesc, xlib.Display, screen,
                    ResolveDesktopWebGpuSymbol(WgpuXlibInstance.EntryPoint));
            }
            else if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid() &&
                     WgpuXlibInstance.IncludesGl(instanceBackends) &&
                     surfaceHandle is { Kind: ProGpuSurfaceKind.Xlib, IsPresentable: true } xlibHandle)
            {
                if (!X11NativeWindowPlatform.TryGetSourceScreen(xlibHandle.DisplayHandle, (nuint)xlibHandle.WindowHandle, out int screen))
                    throw new InvalidOperationException("A live owned source Xlib window is required before GL instance creation.");
                Instance = WgpuXlibInstance.Create(&instanceDesc, xlibHandle.DisplayHandle, screen,
                    ResolveDesktopWebGpuSymbol(WgpuXlibInstance.EntryPoint));
            }
            else
            {
                Instance = Wgpu.CreateInstance(&instanceDesc);
            }
        }
        if (Instance == null)
        {
            throw new InvalidOperationException("Failed to create WebGPU Instance.");
        }

        // 2. Create a native presentation surface when requested.
        if (window != null)
        {
            if (!CanCreateNativeSurface(window))
            {
                throw new InvalidOperationException("Cannot create a WebGPU surface before the native window source is loaded.");
            }

            SafeLog("[WGPUCONTEXT] Creating WebGPU Surface from window\n");
            Surface = CreateWindowPresentationSurface(window);
            SafeLog($"[WGPUCONTEXT] CreateWebGPUSurface returned Surface={(nint)Surface:X}\n");
            if (Surface == null)
            {
                throw new InvalidOperationException("Failed to create WebGPU Surface from window.");
            }
        }
        else if (surfaceHandle is { IsPresentable: true } directSurface)
        {
            SafeLog($"[WGPUCONTEXT] Creating WebGPU Surface from ProGpuSurfaceHandle ({directSurface.Kind})\n");
            Surface = CreateSurfaceFromHandle(in directSurface);
            if (Surface == null)
            {
                throw new InvalidOperationException($"Failed to create a WebGPU Surface from ProGpuSurfaceHandle ({directSurface.Kind}).");
            }
        }
        else if (metalLayer != null)
        {
            SafeLog("[WGPUCONTEXT] Creating WebGPU Surface from CAMetalLayer\n");
            var metalDescriptor = new SurfaceDescriptorFromMetalLayer
            {
                Chain = new ChainedStruct
                {
                    SType = SType.SurfaceDescriptorFromMetalLayer
                },
                Layer = metalLayer
            };
            var surfaceDescriptor = new SurfaceDescriptor
            {
                NextInChain = &metalDescriptor.Chain
            };
            Surface = Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
            if (Surface == null)
            {
                throw new InvalidOperationException("Failed to create a WebGPU Surface from CAMetalLayer.");
            }
        }
        else if (androidNativeWindow != null)
        {
            SafeLog("[WGPUCONTEXT] Creating WebGPU Surface from ANativeWindow\n");
            Surface = CreateAndroidSurface(androidNativeWindow);
            if (Surface == null)
            {
                throw new InvalidOperationException("Failed to create a WebGPU Surface from ANativeWindow.");
            }
        }

        // 3. Request Adapter (synchronously)
        SafeLog("[WGPUCONTEXT] Requesting Adapter\n");
        using var adapterSignal = new ManualResetEventSlim(false);
        var adapterState = new AdapterRequestState(adapterSignal);
        var adapterStateHandle = GCHandle.Alloc(adapterState);

        var requestAdapterOptions = new RequestAdapterOptions
        {
            CompatibleSurface = Surface,
            ForceFallbackAdapter = ForceFallbackAdapter,
            PowerPreference = PowerPreference.HighPerformance
        };

        try
        {
            var onAdapterReceived = new PfnRequestAdapterCallback(&OnAdapterRequested);
            Wgpu.InstanceRequestAdapter(
                Instance,
                &requestAdapterOptions,
                onAdapterReceived,
                (void*)GCHandle.ToIntPtr(adapterStateHandle));
            adapterSignal.Wait();
        }
        finally
        {
            adapterStateHandle.Free();
        }

        SafeLog($"[WGPUCONTEXT] RequestAdapter finished, adapter={adapterState.Result:X}\n");
        if (adapterState.Result == 0)
        {
            throw new InvalidOperationException($"Failed to obtain WebGPU Adapter. {adapterState.Error}");
        }
        Adapter = (WgpuAdapter*)adapterState.Result;

        var adapterProperties = new AdapterProperties();
        Wgpu.AdapterGetProperties(Adapter, &adapterProperties);
        SetAdapterSelectionDiagnostics(new WgpuAdapterSelectionDiagnostics(
            adapterProperties.Name == null ? string.Empty : ReadNativeMessage(adapterProperties.Name),
            adapterProperties.BackendType,
            adapterProperties.AdapterType,
            adapterProperties.DriverDescription == null
                ? string.Empty
                : ReadNativeMessage(adapterProperties.DriverDescription),
            adapterProperties.VendorID,
            adapterProperties.DeviceID,
            Surface != null,
            ForceFallbackAdapter
                ? (Surface != null ? WgpuAdapterSelectionReason.RequiredFallbackSurfaceCompatible : WgpuAdapterSelectionReason.RequiredFallback)
                : Surface != null
                ? WgpuAdapterSelectionReason.HighPerformanceSurfaceCompatible
                : WgpuAdapterSelectionReason.HighPerformance));
        string adapterDiagnostic =
            $"[WGPUCONTEXT] Adapter '{AdapterName}', backend={AdapterBackendType}, requestedBackend={NativeBackendOptions.Preference}, " +
            $"type={AdapterSelectionDiagnostics.AdapterType}, " +
            $"driver='{AdapterSelectionDiagnostics.DriverDescription}', " +
            $"vendor=0x{AdapterSelectionDiagnostics.VendorId:X4}, " +
            $"device=0x{AdapterSelectionDiagnostics.DeviceId:X4}, " +
            $"surfaceCompatible={AdapterSelectionDiagnostics.RequiredCompatibleSurface}, " +
            $"reason={AdapterSelectionDiagnostics.SelectionReason}, " +
            $"softwarePreference={SoftwareDriverPreference}" +
            (string.IsNullOrEmpty(AdapterSelectionDiagnostics.SoftwareTelemetryTag)
                ? string.Empty
                : $", telemetry={AdapterSelectionDiagnostics.SoftwareTelemetryTag}");
        SafeLog(adapterDiagnostic + "\n");
        ProGpuBackendDiagnostics.WriteLine(adapterDiagnostic);
        try
        {
            NativeBackendOptions.ValidateAdapter(AdapterBackendType);
            WgpuAdapterSelectionPolicy.ValidateSelectedAdapter(
                AdapterSelectionDiagnostics.AdapterType,
                AdapterSelectionDiagnostics.Name,
                AdapterSelectionDiagnostics.DriverDescription,
                ForceFallbackAdapter,
                SoftwareDriverPreference);
        }
        catch (NotSupportedException)
        {
            ReleaseAdapterInitializationResources();
            throw;
        }
        if (Dx12CompilerOptions.Preference != WgpuDx12ShaderCompiler.Automatic && AdapterBackendType != BackendType.D3D12)
        {
            ReleaseAdapterInitializationResources();
            throw new NotSupportedException("The explicitly selected D3D12 compiler did not produce a D3D12 adapter.");
        }
        if (OperatingSystem.IsAndroid() && AdapterBackendType != BackendType.Vulkan)
        {
            ReleaseAdapterInitializationResources();
            throw new InvalidOperationException(
                $"Android requires the direct Vulkan WebGPU backend, but wgpu-native selected {AdapterBackendType}.");
        }
        if (OperatingSystem.IsIOS() && AdapterBackendType != BackendType.Metal)
        {
            ReleaseAdapterInitializationResources();
            throw new InvalidOperationException(
                $"iOS requires the direct Metal WebGPU backend, but wgpu-native selected {AdapterBackendType}.");
        }

        // 4. Request Device (synchronously)
        SafeLog("[WGPUCONTEXT] Requesting Device\n");
        using var deviceSignal = new ManualResetEventSlim(false);
        var deviceState = new DeviceRequestState(deviceSignal);
        var deviceStateHandle = GCHandle.Alloc(deviceState);
        var deviceLossStateHandle = GCHandle.Alloc(_deviceLossState);

        var adapterLimits = new SupportedLimits();
        Wgpu.AdapterGetLimits(Adapter, &adapterLimits);
        var requiredLimits = CreateRequiredLimits(adapterLimits);
        var requiredFeatures = stackalloc FeatureName[2];
        uint requiredFeatureCount = 0;
        if (Wgpu.AdapterHasFeature(Adapter, FeatureName.Bgra8UnormStorage))
        {
            requiredFeatures[requiredFeatureCount++] = FeatureName.Bgra8UnormStorage;
        }
        if (Wgpu.AdapterHasFeature(Adapter, FeatureName.TimestampQuery))
        {
            requiredFeatures[requiredFeatureCount++] = FeatureName.TimestampQuery;
        }

        var deviceDesc = new DeviceDescriptor
        {
            Label = (byte*)SilkMarshal.StringToPtr("ProGPU Primary Device"),
            RequiredLimits = &requiredLimits,
            RequiredFeatureCount = requiredFeatureCount,
            RequiredFeatures = requiredFeatureCount == 0 ? null : requiredFeatures,
            DeviceLostCallback = new PfnDeviceLostCallback(&OnDeviceLost),
            DeviceLostUserdata =
                (void*)GCHandle.ToIntPtr(deviceLossStateHandle)
        };

        try
        {
            var onDeviceReceived = new PfnRequestDeviceCallback(&OnDeviceRequested);
            Wgpu.AdapterRequestDevice(
                Adapter,
                &deviceDesc,
                onDeviceReceived,
                (void*)GCHandle.ToIntPtr(deviceStateHandle));
            deviceSignal.Wait();
        }
        catch
        {
            deviceLossStateHandle.Free();
            throw;
        }
        finally
        {
            deviceStateHandle.Free();
            SilkMarshal.Free((nint)deviceDesc.Label);
        }

        SafeLog($"[WGPUCONTEXT] RequestDevice finished, device={deviceState.Result:X}\n");
        if (deviceState.Result == 0)
        {
            deviceLossStateHandle.Free();
            throw new InvalidOperationException($"Failed to obtain WebGPU Device. {deviceState.Error}");
        }
        Device = (Device*)deviceState.Result;
        SupportsTimestampQuery = Wgpu.DeviceHasFeature(Device, FeatureName.TimestampQuery);

        var deviceLimits = new SupportedLimits();
        Wgpu.DeviceGetLimits(Device, &deviceLimits);
        _computeLimits = new(deviceLimits.Limits.MaxStorageBufferBindingSize,
            deviceLimits.Limits.MaxStorageBuffersPerShaderStage, deviceLimits.Limits.MaxComputeInvocationsPerWorkgroup,
            deviceLimits.Limits.MaxComputeWorkgroupSizeX, deviceLimits.Limits.MaxComputeWorkgroupsPerDimension);
        MaxSampledTexturesPerShaderStage = Math.Max(16, deviceLimits.Limits.MaxSampledTexturesPerShaderStage);
        MaxSamplersPerShaderStage = Math.Max(16, deviceLimits.Limits.MaxSamplersPerShaderStage);
        MaxBindGroups = Math.Max(4, deviceLimits.Limits.MaxBindGroups);
        if (deviceLimits.Limits.MaxBufferSize != 0)
        {
            MaxBufferSize = deviceLimits.Limits.MaxBufferSize;
        }
        SupportsReadOnlyAndReadWriteStorageTextures = IsReadWriteStorageTextureSupportEnabled();

        // 5. Retrieve Default Queue
        SafeLog("[WGPUCONTEXT] Getting Default Queue\n");
        Queue = Wgpu.DeviceGetQueue(Device);
        _deviceResourceDomain = new WgpuDeviceResourceDomain(Api, Device);
        _sharedDeviceLifetime = new SharedDeviceLifetime(
            Wgpu,
            Instance,
            Adapter,
            Device,
            Queue,
            _deviceResourceDomain,
            GCHandle.ToIntPtr(deviceLossStateHandle));

        // 6. Hook up validation error callback
        _errorCallback = new PfnErrorCallback(&OnUncapturedError);
        Wgpu.DeviceSetUncapturedErrorCallback(
            Device,
            _errorCallback,
            (void*)GCHandle.ToIntPtr(deviceLossStateHandle));

        // Qualify the freshly created queue before expensive retained-pipeline
        // construction. Some Windows virtual/RDP adapters accept device
        // creation and surface configuration, then report the terminal loss
        // only on the first resource write. Catching that state here avoids a
        // minutes-long driver stall followed by a native submit abort.
        ProbeNativeDevice();
        if (AdapterBackendType == BackendType.D3D12)
        {
            SelectedDx12ShaderCompiler = Dx12CompilerOptions.Preference == WgpuDx12ShaderCompiler.Dxc
                ? WgpuDx12ShaderCompiler.Dxc : WgpuDx12ShaderCompiler.Fxc;
            _dx12CompilerPaths = compilerPaths;
            ProGpuBackendDiagnostics.WriteLine(
                $"[D3D12] Shader compiler={SelectedDx12ShaderCompiler}, requested={Dx12CompilerOptions.Preference}, library='{Dx12CompilerLibraryPath ?? "backend default"}'.");
            ProGpuBackendDiagnostics.WriteLine(
                $"[D3D12] Hit queries={HitTestExecutionPath}, requested={HitTestExecutionPreference}.");
        }

        // 7. Configure Surface if window exists
        if (Surface != null)
        {
            SafeLog("[WGPUCONTEXT] Configuring SwapChain\n");
            uint width = window != null ? (uint)Math.Max(1, window.FramebufferSize.X) : framebufferWidth;
            uint height = window != null ? (uint)Math.Max(1, window.FramebufferSize.Y) : framebufferHeight;
            ConfigureSwapChain(width, height);
            SafeLog("[WGPUCONTEXT] Configuring SwapChain finished\n");
        }

        lock (_activeContexts)
        {
            if (!_activeContexts.Contains(this))
            {
                _activeContexts.Add(this);
            }
        }

        Current = this;
    }

    private void ProbeNativeDevice()
    {
        var descriptor = new BufferDescriptor
        {
            Size = sizeof(uint),
            Usage = BufferUsage.CopyDst | BufferUsage.Storage
        };
        Silk.NET.WebGPU.Buffer* buffer =
            Api.DeviceCreateBuffer(Device, &descriptor);
        if (buffer == null)
        {
            ReportDeviceLost(
                DeviceLostReason.Unknown,
                "WebGPU could not create the device qualification buffer.");
            return;
        }

        try
        {
            uint value = 0;
            Api.QueueWriteBuffer(
                Queue,
                buffer,
                0,
                &value,
                sizeof(uint));
            PollDevice(wait: false);
        }
        finally
        {
            Api.BufferRelease(buffer);
        }
    }

    /// <summary>
    /// Replaces a temporarily lost Android presentation surface without rebuilding the
    /// adapter, device, queue, pipelines, atlases, or retained compositor resources.
    /// </summary>
    public void AttachAndroidNativeWindow(nint nativeWindow, uint framebufferWidth, uint framebufferHeight)
    {
        if (nativeWindow == 0)
            throw new ArgumentException("A valid ANativeWindow pointer is required.", nameof(nativeWindow));

        lock (RenderLock)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (Instance == null || Adapter == null || Device == null)
                throw new InvalidOperationException("The WebGPU device must be initialized before attaching a replacement surface.");

            ReleasePresentationSurfaceCore(waitForDevice: true);
            Surface = CreateAndroidSurface((void*)nativeWindow);
            if (Surface == null)
                throw new InvalidOperationException("Failed to create a replacement WebGPU Surface from ANativeWindow.");

            if (!TryConfigureSwapChain(Math.Max(1u, framebufferWidth), Math.Max(1u, framebufferHeight)))
                throw new InvalidOperationException("The replacement Android WebGPU surface did not expose usable capabilities.");
        }
    }

    /// <summary>
    /// Releases only the Android presentation surface. The device and all reusable GPU
    /// resources remain alive for a later <see cref="AttachAndroidNativeWindow"/> call.
    /// </summary>
    public void DetachAndroidNativeWindow()
    {
        DetachExternalNativePresentationSurface();
    }

    /// <summary>
    /// Releases an exact-ABI native presentation surface while preserving the
    /// external device and all reusable GPU resources.
    /// </summary>
    public void DetachExternalNativePresentationSurface()
    {
        lock (RenderLock)
        {
            if (_isDisposed) return;
            ReleasePresentationSurfaceCore(waitForDevice: true);
        }
    }

    private Surface* CreateAndroidSurface(void* nativeWindow)
    {
        var androidDescriptor = new SurfaceDescriptorFromAndroidNativeWindow
        {
            Chain = new ChainedStruct
            {
                SType = SType.SurfaceDescriptorFromAndroidNativeWindow
            },
            Window = nativeWindow
        };
        var surfaceDescriptor = new SurfaceDescriptor
        {
            NextInChain = &androidDescriptor.Chain
        };
        return Wgpu.InstanceCreateSurface(Instance, &surfaceDescriptor);
    }

    private void ReleaseAdapterInitializationResources()
    {
        ReleasePresentationSurfaceCore(waitForDevice: false);
        if (Adapter != null)
        {
            Wgpu.AdapterRelease(Adapter);
            Adapter = null;
        }
        if (Instance != null)
        {
            Wgpu.InstanceRelease(Instance);
            Instance = null;
        }
    }

    private void ReleasePresentationSurfaceCore(bool waitForDevice)
    {
        // Check the owned view's creating thread before touching its GPU surface.
        _ = _ownedPopupSurfaceLease?.Window;
        if (Surface != null)
        {
            if (waitForDevice && Device != null && !IsDeviceLost) WaitIdle();
            // Externally owned browser surfaces are opaque command-stream handles and
            // have no native WebGPU instance to unconfigure. Exact-ABI native backends
            // own their configuration and must tear it down through the same ABI.
            if (Api is IWebGpuExternalSurfaceApi externalSurface &&
                _isSurfaceConfigured &&
                !IsDeviceLost)
            {
                externalSurface.UnconfigureExternalSurface(Surface);
            }
            else if (BackendKind == WgpuBackendKind.SilkNative &&
                     _isSurfaceConfigured &&
                     !IsDeviceLost)
            {
                Wgpu.SurfaceUnconfigure(Surface);
            }
            Api.SurfaceRelease(Surface);
            Surface = null;
            _isSurfaceConfigured = false;
            _hasSurfaceConfigurationCapabilities = false;
        }
        var nativeViewLease = _ownedPopupSurfaceLease;
        _ownedPopupSurfaceLease = null;
        // Lease.Dispose relinquishes the borrow even if native Hide then fails.
        // The IWindow retains its owned panel for a separate retirement retry;
        // never retain a spent lease and prevent later device cleanup.
        nativeViewLease?.Dispose();
    }

    private Surface* CreateWindowPresentationSurface(IWindow window)
    {
        if (Surface != null || _ownedPopupSurfaceLease is not null)
            throw new InvalidOperationException("A presentation surface is already retained.");
        // One lease for this actual presentation surface, never a per-frame lease
        // or a second device. Ordinary Silk windows keep their existing path.
        var lease = (window as CocoaPopupWindow)?.AcquireRenderLease();
        try
        {
            Surface* surface = window.CreateWebGPUSurface(Wgpu, Instance);
            if (surface == null) return null;
            _ownedPopupSurfaceLease = lease;
            lease = null;
            return surface;
        }
        finally { lease?.Dispose(); }
    }

    internal static NativeInstanceExtras CreateNativeInstanceExtras(
        uint backends, WgpuDx12ShaderCompiler compiler, byte* dxcPath, byte* dxilPath)
    {
        return backends == 0u
            ? default
            : new NativeInstanceExtras
            {
                Chain = new ChainedStruct { SType = (SType)NativeInstanceExtras.STypeValue },
                Backends = backends,
                Dx12ShaderCompiler = compiler switch
                {
                    WgpuDx12ShaderCompiler.Automatic => 0,
                    WgpuDx12ShaderCompiler.Fxc => 1,
                    WgpuDx12ShaderCompiler.Dxc => 2,
                    _ => throw new ArgumentOutOfRangeException(nameof(compiler))
                },
                DxcPath = dxcPath,
                DxilPath = dxilPath
            };
    }

    // wgpu-native 0.19 extension ABI from its public wgpu.h. Silk exposes the
    // standard WebGPU descriptor chain but intentionally does not generate native-only
    // extensions, so this internal sequential representation keeps that boundary explicit.
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeInstanceExtras
    {
        public const uint STypeValue = 0x00030006;

        public ChainedStruct Chain;
        public uint Backends;
        public uint Flags;
        public int Dx12ShaderCompiler;
        public int Gles3MinorVersion;
        public byte* DxilPath;
        public byte* DxcPath;
    }

    // wgpu-native 0.19 surface extension ABI. An Apple frame latency of one
    // avoids an additional full-size CAMetalLayer drawable. Other platforms
    // keep wgpu's default of two frames in flight.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSurfaceConfigurationExtras
    {
        public const uint STypeValue = 0x0003000A;

        public ChainedStruct Chain;
        public uint DesiredMaximumFrameLatency;
    }

    private static WebGPU CreateNativeWebGpuApi()
    {
        if (OperatingSystem.IsIOS())
        {
            return new WebGPU(new LamdaNativeContext(ResolveAppleStaticWebGpuSymbol));
        }

        if (OperatingSystem.IsAndroid())
        {
            return new WebGPU(new LamdaNativeContext(ResolveAndroidWebGpuSymbol));
        }

        return new WebGPU(new LamdaNativeContext(ResolveDesktopWebGpuSymbol));
    }

    private static readonly object s_desktopWebGpuLibraryLock = new();
    private static nint s_desktopWebGpuLibrary;

    private static nint ResolveDesktopWebGpuSymbol(string symbol)
    {
        if (s_desktopWebGpuLibrary == 0)
        {
            lock (s_desktopWebGpuLibraryLock)
            {
                if (s_desktopWebGpuLibrary == 0)
                {
                    s_desktopWebGpuLibrary = LoadDesktopWebGpuLibrary();
                }
            }
        }

        return NativeLibrary.TryGetExport(s_desktopWebGpuLibrary, symbol, out nint address)
            ? address
            : 0;
    }

    private static nint LoadDesktopWebGpuLibrary()
    {
        string libraryName = OperatingSystem.IsWindows()
            ? "wgpu_native.dll"
            : OperatingSystem.IsMacOS()
                ? "libwgpu_native.dylib"
                : "libwgpu_native.so";
        string[] candidates = EnumerateDesktopWebGpuLibraryPaths(
            libraryName,
            AppContext.BaseDirectory,
            RuntimeInformation.RuntimeIdentifier,
            OperatingSystem.IsLinux(),
            RuntimeInformation.ProcessArchitecture,
            File.Exists).ToArray();
        foreach (string candidate in candidates)
        {
            if (NativeLibrary.TryLoad(candidate, out nint library))
                return library;
        }

        if (NativeLibrary.TryLoad(libraryName, out nint systemLibrary))
            return systemLibrary;

        throw new DllNotFoundException(
            $"Unable to load {libraryName}. The packaged runtime asset was expected at '{string.Join("' or '", candidates)}'.");
    }

    /// <summary>
    /// The paths of the packaged WebGPU library, in load order. A .NET built by a Linux distribution reports the
    /// distribution's RID (<c>ubuntu.24.04-x64</c>), while packages carry <c>runtimes/linux-x64/native</c>.
    /// </summary>
    internal static IEnumerable<string> EnumerateDesktopWebGpuLibraryPaths(
        string libraryName,
        string baseDirectory,
        string runtimeIdentifier,
        bool isLinux,
        Architecture architecture,
        Func<string, bool> exists)
    {
        string runtimeAsset = Path.Combine(baseDirectory, "runtimes", runtimeIdentifier, "native", libraryName);
        yield return runtimeAsset;
        string? portableArchitecture = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            Architecture.X86 => "x86",
            _ => null
        };
        if (isLinux && portableArchitecture != null)
        {
            string portable = Path.Combine(
                baseDirectory, "runtimes", "linux-" + portableArchitecture, "native", libraryName);
            if (portable != runtimeAsset && exists(portable))
                yield return portable;
        }

        yield return Path.Combine(baseDirectory, libraryName);
    }

    private static readonly object s_androidWebGpuLibraryLock = new();
    private static nint s_androidWebGpuLibrary;

    private static nint ResolveAndroidWebGpuSymbol(string symbol)
    {
        if (s_androidWebGpuLibrary == 0)
        {
            lock (s_androidWebGpuLibraryLock)
            {
                if (s_androidWebGpuLibrary == 0 &&
                    !NativeLibrary.TryLoad("libwgpu_native.so", out s_androidWebGpuLibrary))
                {
                    throw new DllNotFoundException(
                        "Unable to load libwgpu_native.so. Package the matching Android ABI native library with the application.");
                }
            }
        }

        return NativeLibrary.TryGetExport(s_androidWebGpuLibrary, symbol, out nint address)
            ? address
            : 0;
    }

    private static nint ResolveAppleStaticWebGpuSymbol(string symbol)
    {
        nint program = NativeLibrary.GetMainProgramHandle();
        return NativeLibrary.TryGetExport(
            program,
            symbol,
            out nint address)
                ? address
                : 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAdapterRequested(
        RequestAdapterStatus status,
        WgpuAdapter* adapter,
        byte* message,
        void* userData)
    {
        var state = (AdapterRequestState)GCHandle.FromIntPtr((nint)userData).Target!;
        if (status == RequestAdapterStatus.Success)
        {
            state.Result = (nint)adapter;
        }
        else
        {
            state.Error = ReadNativeMessage(message);
            Console.WriteLine($"[WebGPU] RequestAdapter failed: {state.Error}");
        }

        state.Signal.Set();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDeviceRequested(
        RequestDeviceStatus status,
        Device* device,
        byte* message,
        void* userData)
    {
        var state = (DeviceRequestState)GCHandle.FromIntPtr((nint)userData).Target!;
        if (status == RequestDeviceStatus.Success)
        {
            state.Result = (nint)device;
        }
        else
        {
            state.Error = ReadNativeMessage(message);
            Console.WriteLine($"[WebGPU] RequestDevice failed: {state.Error}");
        }

        state.Signal.Set();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnUncapturedError(ErrorType type, byte* message, void* _)
    {
        string errorMessage = ReadNativeMessage(message);
        Console.WriteLine($"[WebGPU Error] Type: {type}, Message: {errorMessage}");
        OnWebGpuError?.Invoke(type, errorMessage);
        if (_ != null &&
            IsTerminalDeviceFailure(type, errorMessage) &&
            GCHandle.FromIntPtr((nint)_).Target is
                WgpuDeviceLossState lossState &&
            lossState.TryMarkLost(
                DeviceLostReason.Unknown,
                errorMessage))
        {
            OnWebGpuDeviceLost?.Invoke(
                DeviceLostReason.Unknown,
                errorMessage);
        }
    }

    private static bool IsTerminalDeviceFailure(
        ErrorType type,
        string message) =>
        type is ErrorType.Internal or ErrorType.Unknown ||
        message.Contains(
            "device is lost",
            StringComparison.OrdinalIgnoreCase) ||
        message.Contains(
            "device lost",
            StringComparison.OrdinalIgnoreCase) ||
        message.Contains(
            "Creation of a resource failed for a reason other than running out of memory",
            StringComparison.OrdinalIgnoreCase);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnDeviceLost(DeviceLostReason reason, byte* message, void* _)
    {
        if (reason == DeviceLostReason.Destroyed)
        {
            return;
        }

        string errorMessage = ReadNativeMessage(message);
        Console.Error.WriteLine($"[WebGPU Device Lost] Reason: {reason}, Message: {errorMessage}");
        if (_ != null &&
            GCHandle.FromIntPtr((nint)_).Target is
                WgpuDeviceLossState lossState &&
            lossState.TryMarkLost(reason, errorMessage))
        {
            OnWebGpuDeviceLost?.Invoke(reason, errorMessage);
        }
    }

    private static string ReadNativeMessage(byte* message) =>
        (message != null ? SilkMarshal.PtrToString((nint)message) : null) ?? "Unknown error";

    private sealed class AdapterRequestState(ManualResetEventSlim signal)
    {
        public ManualResetEventSlim Signal { get; } = signal;
        public nint Result { get; set; }
        public string? Error { get; set; }
    }

    private sealed class DeviceRequestState(ManualResetEventSlim signal)
    {
        public ManualResetEventSlim Signal { get; } = signal;
        public nint Result { get; set; }
        public string? Error { get; set; }
    }

    public Task InitializeAsync(IWindow? window, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Initialize(window);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Initializes a context owned by an external WebGPU host such as navigator.gpu.
    /// Handles are opaque backend tokens represented through the existing Silk pointer types.
    /// </summary>
    public void InitializeExternal(
        IWebGpuApi api,
        Device* device,
        Queue* queue,
        Surface* surface,
        TextureFormat swapChainFormat,
        uint maxSampledTexturesPerShaderStage = 16,
        uint maxSamplersPerShaderStage = 16,
        uint maxBindGroups = 4,
        bool supportsReadOnlyAndReadWriteStorageTextures = false,
        ulong maxBufferSize = DefaultMaxBufferSize)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(Dx12CompilerOptions);
        Dx12CompilerOptions.ValidateOwnership(false);
        ArgumentNullException.ThrowIfNull(NativeBackendOptions);
        NativeBackendOptions.ValidateOwnership(false);
        if (ForceFallbackAdapter) throw new NotSupportedException("A borrowed device cannot satisfy a new adapter-selection request.");
        if (Api != null || Device != null || _isDisposed)
            throw new InvalidOperationException("The WebGPU context is already initialized or disposed.");
        if (device == null || queue == null || surface == null)
            throw new ArgumentException("External WebGPU device, queue, and surface handles are required.");

        Api = api;
        BackendKind = WgpuBackendKind.BrowserWebGpu;
        RenderLock = new object();
        Device = device;
        Queue = queue;
        Surface = surface;
        SwapChainFormat = swapChainFormat;
        MaxSampledTexturesPerShaderStage = Math.Max(16, maxSampledTexturesPerShaderStage);
        MaxSamplersPerShaderStage = Math.Max(16, maxSamplersPerShaderStage);
        MaxBindGroups = Math.Max(4, maxBindGroups);
        MaxBufferSize = NormalizeMaxBufferSize(maxBufferSize);
        SupportsReadOnlyAndReadWriteStorageTextures = supportsReadOnlyAndReadWriteStorageTextures;
        _deviceResourceDomain = new WgpuDeviceResourceDomain(Api, Device);
        _isSurfaceConfigured = true;
        _lastWidth = 1;
        _lastHeight = 1;
        SetAdapterSelectionDiagnostics(new WgpuAdapterSelectionDiagnostics(
            string.Empty,
            BackendType.Undefined,
            AdapterType.Unknown,
            string.Empty,
            0,
            0,
            true,
            WgpuAdapterSelectionReason.ExternalBrowserHost));

        lock (_activeContexts)
        {
            if (!_activeContexts.Contains(this)) _activeContexts.Add(this);
        }
        Current = this;
    }

    /// <summary>
    /// Initializes an offscreen context from an exact-ABI native backend.
    /// The opaque handles retain the existing typed renderer contract, while
    /// <paramref name="api"/> owns descriptor translation and
    /// <paramref name="lifetime"/> owns the native instance/device chain.
    /// </summary>
    /// <remarks>
    /// This entry point intentionally has no presentation surface. Imported
    /// external-memory textures are created by the backend on this same
    /// device and supplied as render targets. Initialization is O(1) and does
    /// not probe symbols, use reflection, or copy texture data.
    /// </remarks>
    public void InitializeExternalNativeDevice(
        IWebGpuApi api,
        IWebGpuExternalDeviceLifetime lifetime,
        Device* device,
        Queue* queue,
        TextureFormat preferredRenderTargetFormat,
        uint maxSampledTexturesPerShaderStage = 16,
        uint maxSamplersPerShaderStage = 16,
        uint maxBindGroups = 4,
        bool supportsReadOnlyAndReadWriteStorageTextures = false,
        bool supportsTextureFormatsTier1 = false,
        BackendType adapterBackendType = BackendType.Undefined,
        string? adapterName = null,
        AdapterType adapterType = AdapterType.Unknown,
        string? adapterDriverDescription = null,
        uint adapterVendorId = 0,
        uint adapterDeviceId = 0,
        ulong maxBufferSize = DefaultMaxBufferSize)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(Dx12CompilerOptions);
        Dx12CompilerOptions.ValidateOwnership(false);
        ArgumentNullException.ThrowIfNull(NativeBackendOptions);
        NativeBackendOptions.ValidateOwnership(false);
        if (ForceFallbackAdapter) throw new NotSupportedException("A borrowed device cannot satisfy a new adapter-selection request.");
        if (Api != null || Device != null || _isDisposed)
        {
            throw new InvalidOperationException(
                "The WebGPU context is already initialized or disposed.");
        }
        if (device == null || queue == null)
        {
            throw new ArgumentException(
                "External native WebGPU device and queue handles are required.");
        }

        Api = api;
        BackendKind = WgpuBackendKind.DawnNative;
        RenderLock = new object();
        Device = device;
        Queue = queue;
        SwapChainFormat = preferredRenderTargetFormat;
        MaxSampledTexturesPerShaderStage =
            Math.Max(16, maxSampledTexturesPerShaderStage);
        MaxSamplersPerShaderStage =
            Math.Max(16, maxSamplersPerShaderStage);
        MaxBindGroups = Math.Max(4, maxBindGroups);
        MaxBufferSize = NormalizeMaxBufferSize(maxBufferSize);
        SupportsReadOnlyAndReadWriteStorageTextures =
            supportsReadOnlyAndReadWriteStorageTextures;
        SupportsTextureFormatsTier1 =
            supportsTextureFormatsTier1;
        SetAdapterSelectionDiagnostics(new WgpuAdapterSelectionDiagnostics(
            adapterName ?? string.Empty,
            adapterBackendType,
            adapterType,
            adapterDriverDescription ?? string.Empty,
            adapterVendorId,
            adapterDeviceId,
            false,
            WgpuAdapterSelectionReason.ExternalNativeHost));
        _externalDeviceLifetime = lifetime;
        _deviceResourceDomain = new WgpuDeviceResourceDomain(Api, Device);

        lock (_activeContexts)
        {
            if (!_activeContexts.Contains(this))
            {
                _activeContexts.Add(this);
            }
        }
        Current = this;
    }

    /// <summary>
    /// Attaches a presentation surface owned by the exact-ABI external
    /// backend to an already initialized native device.
    /// </summary>
    public void AttachExternalNativePresentationSurface(
        Surface* surface,
        TextureFormat format,
        uint width,
        uint height)
    {
        if (BackendKind != WgpuBackendKind.DawnNative ||
            Api is not IWebGpuExternalSurfaceApi)
        {
            throw new InvalidOperationException(
                "The active external backend does not expose native presentation.");
        }
        if (Surface != null || surface == null)
        {
            throw new InvalidOperationException(
                "A presentation surface is already attached or invalid.");
        }

        Surface = surface;
        SwapChainFormat = format;
        if (!TryConfigureSwapChain(
                Math.Max(1u, width),
                Math.Max(1u, height)))
        {
            Surface = null;
            throw new InvalidOperationException(
                "The external native surface could not be configured.");
        }
    }

    /// <summary>
    /// Creates an additional presentation surface while reusing an initialized context's
    /// instance, adapter, device, and queue. The shared device remains alive until every surface
    /// context has been disposed, regardless of owner disposal order.
    /// Surface creation and configuration are O(1). Immutable device-domain caches can be
    /// shared, while mutable atlases, retained scenes, and render-target state remain local
    /// to each presentation context.
    /// </summary>
    public void InitializeSharedDevice(IWindow window, WgpuContext deviceOwner)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(deviceOwner);
        ArgumentNullException.ThrowIfNull(Dx12CompilerOptions);
        Dx12CompilerOptions.Validate();
        ArgumentNullException.ThrowIfNull(NativeBackendOptions);
        NativeBackendOptions.ValidateAdapter(deviceOwner.AdapterBackendType);
        if (ForceFallbackAdapter && deviceOwner.AdapterSelectionDiagnostics.SelectionReason is not
            (WgpuAdapterSelectionReason.RequiredFallback or WgpuAdapterSelectionReason.RequiredFallbackSurfaceCompatible))
            throw new NotSupportedException("A shared surface cannot replace its owner's adapter with a fallback adapter.");
        if (Dx12CompilerOptions.Preference != WgpuDx12ShaderCompiler.Automatic &&
            Dx12CompilerOptions.Preference != deviceOwner.SelectedDx12ShaderCompiler)
            throw new NotSupportedException("A shared surface cannot change its owner's D3D12 compiler.");
        if (Dx12CompilerOptions.LibraryDirectory != null && !string.Equals(
            Path.GetFullPath(Dx12CompilerOptions.LibraryDirectory).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetDirectoryName(deviceOwner.Dx12CompilerLibraryPath)?.TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("A shared surface cannot replace its owner's DXC libraries.");
        if (_window != null || Instance != null || Surface != null || Device != null)
        {
            throw new InvalidOperationException("The WebGPU context is already initialized.");
        }

        if (deviceOwner.IsDeviceLost)
        {
            throw new WgpuDeviceLostException(
                "Cannot create a shared surface on a lost WebGPU device; resolve its replacement owner first.");
        }
        if (deviceOwner._isDisposed ||
            deviceOwner.Instance == null ||
            deviceOwner.Adapter == null ||
            deviceOwner.Device == null ||
            deviceOwner.Queue == null)
        {
            throw new InvalidOperationException("The shared WebGPU device owner is not initialized.");
        }

        if (!CanCreateNativeSurface(window))
        {
            throw new InvalidOperationException("Cannot create a WebGPU surface before the native window source is loaded.");
        }

        SharedDeviceLifetime sharedDeviceLifetime = deviceOwner._sharedDeviceLifetime?.Acquire()
            ?? throw new InvalidOperationException("The shared WebGPU device lifetime is unavailable.");

        _window = window;
        Wgpu = deviceOwner.Wgpu;
        Api = deviceOwner._rawApi ?? deviceOwner.Api;
        SelectedDx12ShaderCompiler = deviceOwner.SelectedDx12ShaderCompiler;
        _dx12CompilerPaths = deviceOwner._dx12CompilerPaths;
        Instance = deviceOwner.Instance;
        Adapter = deviceOwner.Adapter;
        Device = deviceOwner.Device;
        Queue = deviceOwner.Queue;
        MaxSampledTexturesPerShaderStage = deviceOwner.MaxSampledTexturesPerShaderStage;
        MaxSamplersPerShaderStage = deviceOwner.MaxSamplersPerShaderStage;
        MaxBindGroups = deviceOwner.MaxBindGroups;
        MaxBufferSize = deviceOwner.MaxBufferSize;
        _computeLimits = deviceOwner.ComputeLimits;
        _hitTestExecutionPreference = deviceOwner.HitTestExecutionPreference;
        SupportsReadOnlyAndReadWriteStorageTextures = deviceOwner.SupportsReadOnlyAndReadWriteStorageTextures;
        SupportsTextureFormatsTier1 =
            deviceOwner.SupportsTextureFormatsTier1;
        SupportsTimestampQuery = deviceOwner.SupportsTimestampQuery;
        TimestampPeriodNanoseconds = deviceOwner.TimestampPeriodNanoseconds;
        SetAdapterSelectionDiagnostics(deviceOwner.AdapterSelectionDiagnostics);
        _deviceResourceDomain = deviceOwner._deviceResourceDomain;
        _deviceLossState = deviceOwner._deviceLossState;
        _sharedDeviceLifetime = sharedDeviceLifetime;
        RenderLock = deviceOwner.RenderLock;

        try
        {
            Surface = CreateWindowPresentationSurface(window);
            if (Surface == null)
                throw new InvalidOperationException("Failed to create the shared-device WebGPU surface.");
            ConfigureSwapChain((uint)Math.Max(1, window.FramebufferSize.X), (uint)Math.Max(1, window.FramebufferSize.Y));
        }
        catch
        {
            // Release the GPU surface before its native view and before the
            // owner's shared-device reference, also when configuration throws.
            ReleasePresentationSurfaceCore(waitForDevice: false);
            _sharedDeviceLifetime.Release();
            _sharedDeviceLifetime = null;
            ClearSharedDeviceReferences();
            throw;
        }

        lock (_activeContexts)
        {
            if (!_activeContexts.Contains(this))
            {
                _activeContexts.Add(this);
            }
        }

        Current = this;
    }

    private static bool CanCreateNativeSurface(IWindow window)
    {
        if (window is not IView view || view.Handle == IntPtr.Zero)
        {
            return false;
        }

        return window is INativeWindowSource { Native: not null };
    }

    private void SetAdapterSelectionDiagnostics(
        WgpuAdapterSelectionDiagnostics diagnostics)
    {
        AdapterSelectionDiagnostics = diagnostics;
        AdapterBackendType = diagnostics.BackendType;
        AdapterName = diagnostics.Name;
        ProGpuBackendDiagnostics.WriteLine(
            $"[Image] Base-level sampling path={ImageSamplingPath}, " +
            $"preference={ImageSamplingPreference}, adapter='{AdapterName}', " +
            $"backend={AdapterBackendType}.");
        ProGpuBackendDiagnostics.WriteLine(
            $"[Compute] Glyph rasterization path={GlyphRasterizationPath}, " +
            $"preference={ComputeExecutionPreference}, adapter='{AdapterName}', " +
            $"backend={AdapterBackendType}.");
    }

    /// <summary>
    /// Returns whether both initialized contexts use the same typed WebGPU
    /// device-resource ownership domain.
    /// </summary>
    public bool SharesDeviceWith(WgpuContext? other)
        => other is not null &&
           _deviceResourceDomain is not null &&
           ReferenceEquals(
               _deviceResourceDomain,
               other._deviceResourceDomain);

    public WgpuBindGroupLayoutLease AcquireSharedBindGroupLayout(
        WgpuDeviceResourceKey key,
        BindGroupLayoutDescriptor* descriptor)
    {
        WgpuDeviceResourceDomain domain = DeviceResourceDomain;
        BindGroupLayout* layout =
            domain.AcquireBindGroupLayout(key, descriptor);
        return new WgpuBindGroupLayoutLease(
            this,
            domain,
            key,
            layout);
    }

    public WgpuPipelineLayoutLease AcquireSharedPipelineLayout(
        WgpuDeviceResourceKey key,
        PipelineLayoutDescriptor* descriptor)
    {
        WgpuDeviceResourceDomain domain = DeviceResourceDomain;
        PipelineLayout* layout =
            domain.AcquirePipelineLayout(key, descriptor);
        return new WgpuPipelineLayoutLease(
            this,
            domain,
            key,
            layout);
    }

    public void ConfigureSwapChain(uint width, uint height)
    {
        _ = TryConfigureSwapChain(width, height);
    }

    public bool TryConfigureSwapChain(uint width, uint height, bool refreshCapabilities = false)
    {
        // Keep queue completion and reconfiguration in the same synchronization
        // domain as submissions, including shared-device popup surfaces.
        lock (RenderLock)
        {
            return TryConfigureSwapChainCore(width, height, refreshCapabilities, waitForCompletion: true);
        }
    }

    private bool TryConfigureSwapChainCore(uint width, uint height, bool refreshCapabilities, bool waitForCompletion)
    {
        if (IsDeviceLost)
        {
            _isSurfaceConfigured = false;
            return false;
        }

        if (Surface != null &&
            Api is IWebGpuExternalSurfaceApi externalSurface)
        {
            uint configuredWidth = Math.Max(1u, width);
            uint configuredHeight = Math.Max(1u, height);
            _isSurfaceConfigured = false;
            PresentMode? configuredPresentMode = null;
            if (externalSurface is IWebGpuExternalSurfacePresentationApi presentation)
            {
                configuredPresentMode = presentation.ConfigureExternalSurface(
                    Surface, configuredWidth, configuredHeight, _vsync);
            }
            else
            {
                externalSurface.ConfigureExternalSurface(
                    Surface,
                    configuredWidth,
                    configuredHeight);
            }
            if (IsDeviceLost)
            {
                return false;
            }
            _lastWidth = configuredWidth;
            _lastHeight = configuredHeight;
            _configuredPresentMode = configuredPresentMode;
            _isSurfaceConfigured = true;
            _hasSurfaceConfigurationCapabilities = true;
            SurfaceConfigurationCount++;
            return true;
        }
        if (BackendKind == WgpuBackendKind.BrowserWebGpu)
        {
            _lastWidth = Math.Max(1, width);
            _lastHeight = Math.Max(1, height);
            _configuredPresentMode = null;
            _isSurfaceConfigured = true;
            return true;
        }
        if (Surface == null || Device == null)
        {
            return false;
        }

        bool pollWithoutWaiting = !waitForCompletion && BackendKind == WgpuBackendKind.SilkNative;
        if (pollWithoutWaiting)
        {
            if (!PollNativeDeviceCore(wait: false))
            {
                // Do not mutate cached surface state, query capabilities or log
                // a configuration on a pending render-time attempt. Its caller
                // retains the presentation request and retries on a later tick.
                return false;
            }
            MarkSubmittedWorkDrained();
        }

        long configurationStart = Stopwatch.GetTimestamp();

        // Synchronize GLFW window VSync state with WebGPU context VSync state dynamically
        if (_window != null)
        {
            _window.VSync = _vsync;
        }

        // Surface capabilities are stable for the lifetime of a native surface. Keep
        // the selected immutable values across size-only reconfiguration; querying and
        // freeing the native capability arrays on every resize can block the event loop.
        if (refreshCapabilities || !_hasSurfaceConfigurationCapabilities)
        {
            var capabilities = new SurfaceCapabilities();
            Wgpu.SurfaceGetCapabilities(Surface, Adapter, &capabilities);
            try
            {
                ReadOnlySpan<TextureFormat> formats = capabilities.FormatCount > 0 && capabilities.Formats != null
                    ? new ReadOnlySpan<TextureFormat>(capabilities.Formats, checked((int)capabilities.FormatCount))
                    : ReadOnlySpan<TextureFormat>.Empty;
                ReadOnlySpan<CompositeAlphaMode> alphaModes = capabilities.AlphaModeCount > 0 && capabilities.AlphaModes != null
                    ? new ReadOnlySpan<CompositeAlphaMode>(capabilities.AlphaModes, checked((int)capabilities.AlphaModeCount))
                    : ReadOnlySpan<CompositeAlphaMode>.Empty;
                ReadOnlySpan<PresentMode> presentModes = capabilities.PresentModeCount > 0 && capabilities.PresentModes != null
                    ? new ReadOnlySpan<PresentMode>(capabilities.PresentModes, checked((int)capabilities.PresentModeCount))
                    : ReadOnlySpan<PresentMode>.Empty;

                if (!CanConfigureSurface(formats, alphaModes, presentModes))
                {
                    ProGpuBackendDiagnostics.WriteLine(
                        $"[WebGPU Context] Deferring SwapChain configuration for {width}x{height}: " +
                        $"formats={formats.Length}, alphaModes={alphaModes.Length}, presentModes={presentModes.Length}.");
                    _hasSurfaceConfigurationCapabilities = false;
                    return false;
                }

                _cachedSurfaceFormat = ChooseSurfaceFormat(formats);
                _cachedCompositeAlphaMode = ChooseCompositeAlphaMode(
                    _window?.TransparentFramebuffer == true,
                    alphaModes);
                _cachedVsyncPresentMode = ChoosePresentMode(true, presentModes);
                _cachedUncappedPresentMode = ChoosePresentMode(false, presentModes);
                _hasSurfaceConfigurationCapabilities = true;
            }
            finally
            {
                Wgpu.SurfaceCapabilitiesFreeMembers(capabilities);
            }
        }

        TextureFormat swapChainFormat = _cachedSurfaceFormat;
        CompositeAlphaMode alphaMode = _cachedCompositeAlphaMode;
        PresentMode presentMode = _vsync ? _cachedVsyncPresentMode : _cachedUncappedPresentMode;

        ProGpuBackendDiagnostics.WriteLine($"[WebGPU Context] Configuring SwapChain: {width}x{height}, VSync: {_vsync}, Selected Mode: {presentMode}");

        // Configure only the latest physical size selected by the normal render tick.
        var surfaceExtras = new NativeSurfaceConfigurationExtras
        {
            Chain = new ChainedStruct
            {
                SType = (SType)NativeSurfaceConfigurationExtras.STypeValue
            },
            DesiredMaximumFrameLatency = Math.Max(1u, DesiredMaximumFrameLatency)
        };
        var config = new SurfaceConfiguration
        {
            NextInChain = &surfaceExtras.Chain,
            Device = Device,
            Format = swapChainFormat,
            Usage = _surfaceCopiesRequested && CanConfigureSurfaceCopyDst(BackendKind, AdapterBackendType)
                ? TextureUsage.RenderAttachment | TextureUsage.CopyDst
                : TextureUsage.RenderAttachment,
            AlphaMode = alphaMode,
            PresentMode = presentMode,
            Width = width > 0 ? width : 1,
            Height = height > 0 ? height : 1
        };

        // The pinned wgpu-core surface_configure calls Maintain::Wait itself.
        // Its timed blocking path can advance retirement without actual fence
        // completion. A render tick must defer a pending native resize rather
        // than block its event thread. Explicit synchronous configuration keeps
        // its drain contract. Both paths retain RenderLock through configuration
        // so another host cannot submit between completion and SurfaceConfigure.
        if (!pollWithoutWaiting)
        {
            WaitIdle();
        }
        _isSurfaceConfigured = false;
        if (IsDeviceLost)
        {
            return false;
        }
        Wgpu.SurfaceConfigure(Surface, &config);
        if (IsDeviceLost)
        {
            return false;
        }
        SwapChainFormat = swapChainFormat;
        _lastWidth = config.Width;
        _lastHeight = config.Height;
        _configuredPresentMode = presentMode;
        _isSurfaceConfigured = true;
        double elapsedMilliseconds = Stopwatch.GetElapsedTime(configurationStart).TotalMilliseconds;
        SurfaceConfigurationCount++;
        SurfaceConfigurationTimeMs += elapsedMilliseconds;
        MaximumSurfaceConfigurationTimeMs = Math.Max(MaximumSurfaceConfigurationTimeMs, elapsedMilliseconds);
        return true;
    }

    /// <summary>
    /// Invalidates presentation state after a recoverable surface acquisition
    /// failure so the next attempt refreshes capabilities and configuration.
    /// </summary>
    public void InvalidateSurfaceConfiguration()
    {
        _isSurfaceConfigured = false;
        _hasSurfaceConfigurationCapabilities = false;
    }

    /// <summary>
    /// Applies the shared recovery policy after an unsuccessful surface acquisition.
    /// The caller must release any returned texture before calling this method.
    /// Returns true when the host should schedule another frame, or false for a
    /// terminally lost device. Out-of-memory and invalid statuses fail explicitly.
    /// No acquisition, configuration, device recreation or scheduling is performed.
    /// </summary>
    public bool HandleSurfaceAcquisitionFailure(SurfaceGetCurrentTextureStatus status)
    {
        switch (status)
        {
            case SurfaceGetCurrentTextureStatus.Timeout:
                return !IsDeviceLost;
            case SurfaceGetCurrentTextureStatus.Outdated:
            case SurfaceGetCurrentTextureStatus.Lost:
                InvalidateSurfaceConfiguration();
                return !IsDeviceLost;
            case SurfaceGetCurrentTextureStatus.DeviceLost:
                ReportDeviceLost(DeviceLostReason.Unknown,
                    "The presentation surface reported device loss.");
                return false;
            case SurfaceGetCurrentTextureStatus.OutOfMemory:
                throw new OutOfMemoryException(
                    "The WebGPU presentation surface ran out of memory.");
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status,
                    "Expected a known unsuccessful surface acquisition status.");
        }
    }

    public static bool CanConfigureSurface(
        ReadOnlySpan<TextureFormat> formats,
        ReadOnlySpan<CompositeAlphaMode> alphaModes,
        ReadOnlySpan<PresentMode> presentModes)
    {
        return !formats.IsEmpty && !alphaModes.IsEmpty && !presentModes.IsEmpty;
    }

    /// <summary>
    /// Chooses an encoded-color presentation target. ProGPU theme, vector, and text
    /// colors are stored as sRGB channel values and the compositor writes those values
    /// directly. A non-sRGB attachment preserves the established desktop and Metal
    /// output; selecting an *Srgb format would encode the channels a second time.
    /// </summary>
    public static TextureFormat ChooseSurfaceFormat(ReadOnlySpan<TextureFormat> formats)
    {
        if (formats.IsEmpty)
            throw new ArgumentException("At least one surface format is required.", nameof(formats));

        ReadOnlySpan<TextureFormat> preferred =
            [TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
        for (int preferredIndex = 0; preferredIndex < preferred.Length; preferredIndex++)
        {
            for (int availableIndex = 0; availableIndex < formats.Length; availableIndex++)
            {
                if (formats[availableIndex] == preferred[preferredIndex])
                    return preferred[preferredIndex];
            }
        }

        return formats[0];
    }

    public static CompositeAlphaMode ChooseCompositeAlphaMode(
        bool transparentFramebuffer,
        ReadOnlySpan<CompositeAlphaMode> alphaModes)
    {
        if (alphaModes.IsEmpty)
        {
            return transparentFramebuffer
                ? CompositeAlphaMode.Premultiplied
                : CompositeAlphaMode.Opaque;
        }

        if (transparentFramebuffer)
        {
            if (alphaModes.Contains(CompositeAlphaMode.Premultiplied))
            {
                return CompositeAlphaMode.Premultiplied;
            }
            if (alphaModes.Contains(CompositeAlphaMode.Unpremultiplied))
            {
                return CompositeAlphaMode.Unpremultiplied;
            }
            if (alphaModes.Contains(CompositeAlphaMode.Inherit))
            {
                return CompositeAlphaMode.Inherit;
            }
        }
        else if (alphaModes.Contains(CompositeAlphaMode.Opaque))
        {
            return CompositeAlphaMode.Opaque;
        }

        return alphaModes[0];
    }

    public static PresentMode ChoosePresentMode(bool vsync, ReadOnlySpan<PresentMode> presentModes)
    {
        if (presentModes.IsEmpty)
        {
            return PresentMode.Fifo;
        }

        if (!vsync)
        {
            for (int i = 0; i < presentModes.Length; i++)
            {
                if (presentModes[i] == PresentMode.Immediate)
                {
                    return PresentMode.Immediate;
                }
            }
        }

        for (int i = 0; i < presentModes.Length; i++)
        {
            if (presentModes[i] == PresentMode.Fifo)
            {
                return PresentMode.Fifo;
            }
        }

        return presentModes[0];
    }

    public bool CanBindWpfShaderEffectMask(int activeSamplerRegisterCount)
    {
        return CanBindWpfShaderEffectMask(
            activeSamplerRegisterCount,
            MaxSampledTexturesPerShaderStage,
            MaxSamplersPerShaderStage,
            MaxBindGroups);
    }

    public static bool CanBindWpfShaderEffectMask(
        int activeSamplerRegisterCount,
        uint maxSampledTexturesPerShaderStage,
        uint maxSamplersPerShaderStage,
        uint maxBindGroups)
    {
        if (activeSamplerRegisterCount < 0)
        {
            return false;
        }

        var requiredTextureAndSamplerCount = checked((uint)activeSamplerRegisterCount + 1u);
        return maxBindGroups >= 4
            && maxSampledTexturesPerShaderStage >= requiredTextureAndSamplerCount
            && maxSamplersPerShaderStage >= requiredTextureAndSamplerCount;
    }

    private static ulong NormalizeMaxBufferSize(ulong maxBufferSize) =>
        maxBufferSize == 0 ? DefaultMaxBufferSize : maxBufferSize;

    private static RequiredLimits CreateRequiredLimits(SupportedLimits adapterLimits)
    {
        var requiredLimits = new RequiredLimits
        {
            Limits = adapterLimits.Limits
        };

        if (requiredLimits.Limits.MaxSampledTexturesPerShaderStage < 16)
        {
            requiredLimits.Limits.MaxSampledTexturesPerShaderStage = 16;
        }

        if (requiredLimits.Limits.MaxSamplersPerShaderStage < 16)
        {
            requiredLimits.Limits.MaxSamplersPerShaderStage = 16;
        }

        if (requiredLimits.Limits.MaxBindGroups < 4)
        {
            requiredLimits.Limits.MaxBindGroups = 4;
        }

        return requiredLimits;
    }

    private static bool IsReadWriteStorageTextureSupportEnabled()
    {
        // wgpuInstanceHasWGSLLanguageFeature aborts in the current wgpu-native build, so keep this explicit.
        var value = Environment.GetEnvironmentVariable("PROGPU_ENABLE_READWRITE_STORAGE_TEXTURES");
        return string.Equals(value, "1", StringComparison.Ordinal) ||
               string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    public void ReconfigureIfNeeded(uint width, uint height)
    {
        _ = TryReconfigureIfNeeded(width, height);
    }

    public bool TryReconfigureIfNeeded(uint width, uint height)
    {
        return TryReconfigureIfNeededCore(width, height, waitForCompletion: true);
    }

    /// <summary>
    /// Attempts reconfiguration with explicit control over Silk-native queue
    /// waiting. When <paramref name="waitForNativeCompletion"/> is false, pending
    /// work returns false without reconfiguring; the caller must defer acquisition
    /// and preserve its presentation request. External/browser providers retain
    /// their existing configuration contracts. The two-argument overload keeps
    /// the original synchronous drain, including for one-shot presenters.
    /// </summary>
    public bool TryReconfigureIfNeeded(uint width, uint height, bool waitForNativeCompletion)
    {
        return TryReconfigureIfNeededCore(width, height, waitForNativeCompletion);
    }

    private bool TryReconfigureIfNeededCore(uint width, uint height, bool waitForCompletion)
    {
        lock (RenderLock)
        {
            if (!_isSurfaceConfigured ||
                width != _lastWidth ||
                height != _lastHeight)
            {
                return TryConfigureSwapChainCore(width, height, refreshCapabilities: false, waitForCompletion);
            }

            return _isSurfaceConfigured;
        }
    }

    public void PollDevice(bool wait)
    {
        lock (RenderLock)
        {
            if (BackendKind == WgpuBackendKind.SilkNative &&
                Device != null &&
                !_isDisposed)
            {
                _ = PollNativeDeviceCore(wait);
                if (wait)
                {
                    MarkSubmittedWorkDrained();
                }
            }
            else if (BackendKind ==
                         WgpuBackendKind.DawnNative &&
                     Device != null &&
                     !_isDisposed)
            {
                IWebGpuExternalDeviceLifetime? lifetime =
                    _externalDeviceLifetime;
                if (lifetime is not null)
                {
                    lifetime.Poll(wait);
                    if (wait)
                    {
                        MarkSubmittedWorkDrained();
                    }
                }
            }
        }
    }

    // The caller holds RenderLock and has admitted a live Silk-native device.
    private bool PollNativeDeviceCore(bool wait)
    {
        if (_devicePollAddress == 0)
        {
            _devicePollAddress = Wgpu.Context.GetProcAddress("wgpuDevicePoll");
        }
        var poll = (delegate* unmanaged[Cdecl]<Device*, uint, void*, uint>)_devicePollAddress;
        return PollNativeQueueCompletion(Device, poll, wait);
    }

    // The pinned wgpu-native blocking poll can report completion after an
    // internal timeout without observing the GPU fence. Keep WaitIdle's drain
    // contract by polling actual progress, never by trusting elapsed time.
    internal static bool PollNativeQueueCompletion(Device* device,
        delegate* unmanaged[Cdecl]<Device*, uint, void*, uint> poll, bool wait)
    {
        while (poll(device, 0, null) == 0)
        {
            if (!wait) return false;
            Thread.Sleep(1);
        }
        return true;
    }

    private void MarkSubmittedWorkDrained()
    {
        long submittedQueueWork =
            Volatile.Read(ref _queueSubmissionCount);
        Volatile.Write(
            ref _drainedQueueSubmissionCount,
            submittedQueueWork);
        Volatile.Write(
            ref _polledQueueSubmissionCount,
            submittedQueueWork);
    }

    public bool TryCaptureNativeResourceSnapshot(out WgpuNativeResourceSnapshot snapshot)
    {
        snapshot = default;
        if (BackendKind != WgpuBackendKind.SilkNative ||
            Instance == null ||
            _isDisposed)
        {
            return false;
        }

        lock (RenderLock)
        {
            if (_isDisposed || Instance == null)
            {
                return false;
            }

            if (_generateReportAddress == 0)
            {
                _generateReportAddress = Wgpu.Context.GetProcAddress("wgpuGenerateReport");
            }

            if (_generateReportAddress == 0)
            {
                return false;
            }

            WgpuGlobalReportNative report = default;
            var generateReport =
                (delegate* unmanaged[Cdecl]<Instance*, WgpuGlobalReportNative*, void>)
                _generateReportAddress;
            generateReport(Instance, &report);

            WgpuHubReportNative hub = AdapterBackendType switch
            {
                BackendType.Metal => report.Metal,
                BackendType.Vulkan => report.Vulkan,
                BackendType.D3D12 => report.Dx12,
                BackendType.OpenGL => report.Gl,
                _ => default
            };

            ulong metalBytes = 0;
            bool hasMetalAllocatedBytes =
                AdapterBackendType == BackendType.Metal &&
                MacMetalMemory.TryGetCurrentAllocatedBytes(out metalBytes);
            snapshot = new WgpuNativeResourceSnapshot(
                WgpuRegistrySnapshot.FromNative(hub.CommandBuffers),
                WgpuRegistrySnapshot.FromNative(hub.Buffers),
                WgpuRegistrySnapshot.FromNative(hub.Textures),
                WgpuRegistrySnapshot.FromNative(hub.TextureViews),
                WgpuRegistrySnapshot.FromNative(hub.BindGroups),
                WgpuRegistrySnapshot.FromNative(hub.BindGroupLayouts),
                WgpuRegistrySnapshot.FromNative(hub.ShaderModules),
                WgpuRegistrySnapshot.FromNative(hub.RenderPipelines),
                WgpuRegistrySnapshot.FromNative(hub.ComputePipelines),
                hasMetalAllocatedBytes ? metalBytes : 0)
            {
                MetalAllocatedBytesAvailable = hasMetalAllocatedBytes,
            };
            return true;
        }
    }

    public void WaitIdle()
    {
        PollDevice(wait: true);
    }

    public ShaderModuleVerificationStatus GetShaderModuleVerificationStatus(ShaderModule* module, out string errors)
    {
        errors = string.Empty;
        if (module == null || Device == null || _isDisposed)
        {
            errors = "Cannot verify a shader module without an active WebGPU device.";
            return ShaderModuleVerificationStatus.Invalid;
        }

        // wgpu-native currently aborts the process from wgpuShaderModuleGetCompilationInfo.
        // Keep verification process-safe and report that preflight diagnostics are
        // unavailable instead of claiming unchecked user shader modules are verified.
        // Pipeline creation/device error callbacks remain
        // responsible for detailed diagnostics until a safe native diagnostics API exists.
        errors = "WebGPU shader module verification is unavailable for this backend; render pipeline creation will validate the module.";
        return ShaderModuleVerificationStatus.Unavailable;
    }

    public bool VerifyShaderModule(ShaderModule* module, out string errors)
    {
        return GetShaderModuleVerificationStatus(module, out errors) == ShaderModuleVerificationStatus.Verified;
    }

    public Task<(ShaderModuleVerificationStatus Status, string Errors)> VerifyShaderModuleAsync(
        ShaderModule* module,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var status = GetShaderModuleVerificationStatus(module, out var errors);
        return Task.FromResult((status, errors));
    }

    public Task WaitIdleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WaitIdle();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_isDisposed) return;

        lock (RenderLock)
        {
            if (_isDisposed) return;

            Disposing?.Invoke(this);

            FrameGraphProfiler? attachedProfiler = FrameProfiler;
            if (attachedProfiler != null)
            {
                if (_rawApi != null)
                {
                    Api = _rawApi;
                }
                FrameProfiler = null;
                attachedProfiler.ReleaseGpuResources();
            }

            lock (DisposalLock) _closingPipelineCacheRetirement = true;
            CleanupPendingResources();

            if (!IsDeviceLost)
            {
                WaitIdle();
            }

            if (Current == this)
            {
                Current = null;
            }
            
            lock (_activeContexts)
            {
                _activeContexts.Remove(this);
            }
            
            ReleasePresentationSurfaceCore(waitForDevice: false);

            WgpuDeviceResourceDomain? deviceResourceDomain =
                _deviceResourceDomain;
            SharedDeviceLifetime? sharedDeviceLifetime =
                _sharedDeviceLifetime;
            sharedDeviceLifetime?.Release();
            if (sharedDeviceLifetime is null)
            {
                deviceResourceDomain?.Dispose();
                _externalDeviceLifetime?.Dispose();
            }
            _sharedDeviceLifetime = null;
            _externalDeviceLifetime = null;
            ExternalTextureImporter = null;
            ClearSharedDeviceReferences();
            
            _isDisposed = true;
        }
        
        GC.SuppressFinalize(this);
    }

    private void ClearSharedDeviceReferences()
    {
        SelectedDx12ShaderCompiler = null;
        _dx12CompilerPaths = null;
        Queue = null;
        Device = null;
        Adapter = null;
        Instance = null;
        _deviceResourceDomain = null;
    }

    private sealed class SharedDeviceLifetime
    {
        private readonly object _sync = new();
        private WebGPU? _wgpu;
        private Instance* _instance;
        private WgpuAdapter* _adapter;
        private Device* _device;
        private Queue* _queue;
        private WgpuDeviceResourceDomain? _deviceResourceDomain;
        private nint _deviceLossStateHandle;
        private int _referenceCount = 1;

        public SharedDeviceLifetime(
            WebGPU wgpu,
            Instance* instance,
            WgpuAdapter* adapter,
            Device* device,
            Queue* queue,
            WgpuDeviceResourceDomain deviceResourceDomain,
            nint deviceLossStateHandle)
        {
            _wgpu = wgpu;
            _instance = instance;
            _adapter = adapter;
            _device = device;
            _queue = queue;
            _deviceResourceDomain = deviceResourceDomain;
            _deviceLossStateHandle = deviceLossStateHandle;
        }

        public SharedDeviceLifetime Acquire()
        {
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_referenceCount == 0, this);
                _referenceCount++;
                return this;
            }
        }

        public void Release()
        {
            WebGPU? wgpu;
            Instance* instance;
            WgpuAdapter* adapter;
            Device* device;
            Queue* queue;
            WgpuDeviceResourceDomain? deviceResourceDomain;
            nint deviceLossStateHandle;
            lock (_sync)
            {
                if (_referenceCount == 0 || --_referenceCount != 0)
                {
                    return;
                }

                wgpu = _wgpu;
                instance = _instance;
                adapter = _adapter;
                device = _device;
                queue = _queue;
                deviceResourceDomain = _deviceResourceDomain;
                deviceLossStateHandle = _deviceLossStateHandle;
                _wgpu = null;
                _instance = null;
                _adapter = null;
                _device = null;
                _queue = null;
                _deviceResourceDomain = null;
                _deviceLossStateHandle = 0;
            }

            if (wgpu == null)
            {
                return;
            }

            deviceResourceDomain?.Dispose();
            if (queue != null)
            {
                wgpu.QueueRelease(queue);
            }
            if (device != null)
            {
                wgpu.DeviceDestroy(device);
                wgpu.DeviceRelease(device);
            }
            if (adapter != null)
            {
                wgpu.AdapterRelease(adapter);
            }
            if (instance != null)
            {
                wgpu.InstanceRelease(instance);
            }
            if (deviceLossStateHandle != 0)
            {
                GCHandle.FromIntPtr(deviceLossStateHandle).Free();
            }
        }
    }

    private sealed class WgpuDeviceLossState
    {
        private int _isLost;

        public bool IsLost => Volatile.Read(ref _isLost) != 0;

        public bool TryMarkLost(
            DeviceLostReason reason,
            string message) =>
            reason != DeviceLostReason.Destroyed &&
            Interlocked.Exchange(ref _isLost, 1) == 0;
    }

    ~WgpuContext()
    {
        // Do not call Dispose() or native WebGPU release APIs during finalization.
        // During process exit or AssemblyLoadContext unload, the native wgpu_native library 
        // may already be unloaded, causing native entry point calls to crash with a segfault (139).
    }
}
