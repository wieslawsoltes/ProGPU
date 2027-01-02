using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Media.Audio;
using ProGPU.Media.Editing;
using Silk.NET.WebGPU;

namespace ProGPU.Windows.Media;

/// <summary>
/// Hardware-encoded Windows DXGI/D3D11/Media Foundation
/// <see cref="IMediaHardwareEncoderSessionFactory"/> for
/// <see cref="MediaComputeTimelineExportProvider"/>.
/// </summary>
/// <remarks>
/// Renders each WebGPU compute timeline output directly into a bounded 3-slot
/// keyed-mutex DXGI <c>Bgra8Unorm</c> surface ring shared with Dawn D3D12
/// (zero CPU video readback), submits tracked DXGI samples (<c>IMFTrackedSample</c>)
/// to the native Media Foundation H.264 <c>IMFSinkWriter</c>, optionally encodes
/// synchronized retimed PCM16 audio via the native Media Foundation AAC transform,
/// and atomically commits the finalized MP4 file.
/// </remarks>
public sealed class WindowsMediaFoundationComputeEncoderSessionFactory :
    IMediaHardwareEncoderSessionFactory
{
    public const string DefaultFactoryId = "progpu.windows.mediafoundation.compute-hardware-encoder";
    private const uint MaximumDimension = 16_384;

    public WindowsMediaFoundationComputeEncoderSessionFactory(int priority = 220)
    {
        Priority = priority;
    }

    public string Id => DefaultFactoryId;

    public int Priority { get; }

    /// <summary>
    /// Creates a <see cref="MediaComputeTimelineExportProvider"/> backed by this
    /// Windows DXGI / Media Foundation hardware encoder factory.
    /// </summary>
    public MediaComputeTimelineExportProvider CreateExportProvider(
        Func<MediaCompositionExportRequest, IMediaComputeVideoSourceResolver?>? videoResolverFactory = null,
        Func<MediaCompositionExportRequest, IMediaComputeAudioSourceResolver?>? audioResolverFactory = null) =>
        new(this, Priority, videoResolverFactory, audioResolverFactory);

    public bool CanCreateSession(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        return CanCreateSessionCore(
            request,
            graph,
            OperatingSystem.IsWindows(),
            WindowsMediaFoundationCompositionExportProvider.TryGetActiveD3D12DawnContext(out _));
    }

    internal static bool CanCreateSessionCore(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph,
        bool isWindows,
        bool hasD3D12DawnContext)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        MediaCompositionEncodingProfile profile = request.EncodingProfile;
        if (!isWindows ||
            !hasD3D12DawnContext ||
            !request.HasComputeGraph ||
            string.IsNullOrWhiteSpace(request.DestinationPath) ||
            !string.Equals(profile.ContainerSubtype, "MPEG4", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(profile.VideoSubtype, "H264", StringComparison.OrdinalIgnoreCase) ||
            profile.Width is 0 or > MaximumDimension ||
            profile.Height is 0 or > MaximumDimension ||
            (profile.Width & 1u) != 0 ||
            (profile.Height & 1u) != 0 ||
            profile.VideoBitrate == 0 ||
            profile.FrameRateNumerator == 0 ||
            profile.FrameRateDenominator == 0 ||
            (ulong)profile.FrameRateNumerator > (ulong)TimeSpan.TicksPerSecond * profile.FrameRateDenominator)
        {
            return false;
        }

        if (profile.AudioSubtype is not null)
        {
            if (!string.Equals(profile.AudioSubtype, "AAC", StringComparison.OrdinalIgnoreCase) ||
                profile.AudioChannelCount is not (1u or 2u) ||
                profile.AudioSampleRate is not (44_100u or 48_000u) ||
                profile.AudioBitrate is not (96_000u or 128_000u or 160_000u or 192_000u))
            {
                return false;
            }
        }

        return ResolveDuration(request, graph) > TimeSpan.Zero;
    }

    public MediaCompositionExportCapabilities DescribeCapabilities(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        return new MediaCompositionExportCapabilities(
            ProviderId: Id,
            VideoPath: MediaCompositionExportVideoPath.NativeGpuSurface,
            AudioPath: request.EncodingProfile.AudioSubtype is null
                ? MediaCompositionExportAudioPath.None
                : MediaCompositionExportAudioPath.CpuBuffer,
            HardwareVideoEncoderRequested: true,
            HardwareVideoEncoderGuaranteed: false,
            EffectsBakedOnGpu: true,
            Limitation:
                "Media Foundation negotiates the installed DXGI H.264 encoder at runtime; " +
                "video frames execute zero-readback through a 3-slot keyed-mutex DXGI/Dawn ring.");
    }

    public IMediaHardwareEncoderSession CreateSession(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Windows Media Foundation compute timeline hardware export is available only on Windows.");
        }
        if (!WindowsMediaFoundationCompositionExportProvider.TryGetActiveD3D12DawnContext(out DawnGpuContext? dawn) ||
            dawn is null)
        {
            throw new NotSupportedException(
                "Windows compute timeline hardware export requires an active Dawn D3D12 WebGPU context.");
        }
        if (!CanCreateSessionCore(request, graph, isWindows: true, hasD3D12DawnContext: true))
        {
            throw new ArgumentException(
                "The export request profile is not supported by the Windows compute hardware encoder.",
                nameof(request));
        }

        string fullDestination = Path.GetFullPath(request.DestinationPath);
        string destinationDirectory = Path.GetDirectoryName(fullDestination)
            ?? throw new InvalidOperationException("Destination path has no directory.");
        Directory.CreateDirectory(destinationDirectory);

        string temporaryPath = Path.Combine(
            destinationDirectory,
            $".{Path.GetFileNameWithoutExtension(fullDestination)}.{Guid.NewGuid():N}.tmp.mp4");

        bool comInitialized = false;
        bool mfStarted = false;
        nint d3dDevice = 0;
        nint d3dContext = 0;
        nint dxgiManager = 0;
        nint sinkWriter = 0;
        nint videoOutputType = 0;
        nint videoInputType = 0;
        nint audioOutputType = 0;
        nint audioInputType = 0;

        try
        {
            WindowsMediaNative.InitializeCom();
            comInitialized = true;
            WindowsMediaNative.StartupMediaFoundation();
            mfStarted = true;

            d3dDevice = WindowsMediaNative.CreateD3D11Device(out d3dContext);
            dxgiManager = WindowsMediaNative.CreateDxgiDeviceManager(d3dDevice);
            sinkWriter = WindowsMediaNative.CreateTranscodeSinkWriter(temporaryPath, dxgiManager);

            MediaCompositionEncodingProfile profile = request.EncodingProfile;
            videoOutputType = WindowsMediaNative.CreateH264VideoType(
                profile.Width,
                profile.Height,
                profile.VideoBitrate,
                profile.FrameRateNumerator,
                profile.FrameRateDenominator);
            videoInputType = WindowsMediaNative.CreateArgb32VideoType(
                profile.Width,
                profile.Height,
                profile.FrameRateNumerator,
                profile.FrameRateDenominator);
            uint videoStream = WindowsMediaNative.AddSinkWriterStream(sinkWriter, videoOutputType);
            WindowsMediaNative.SetSinkWriterInputType(sinkWriter, videoStream, videoInputType);

            WindowsMfComputeAudioEncoderSink? audioSink = null;
            if (profile.AudioSubtype is not null)
            {
                audioOutputType = WindowsMediaNative.CreateAacAudioType(
                    profile.AudioChannelCount,
                    profile.AudioSampleRate,
                    profile.AudioBitrate);
                audioInputType = WindowsMediaNative.CreatePcmAudioType(
                    profile.AudioChannelCount,
                    profile.AudioSampleRate);
                uint audioStream = WindowsMediaNative.AddSinkWriterStream(sinkWriter, audioOutputType);
                WindowsMediaNative.SetSinkWriterInputType(sinkWriter, audioStream, audioInputType);
                audioSink = new WindowsMfComputeAudioEncoderSink(
                    sinkWriter,
                    audioStream,
                    new MediaAudioFormat(
                        checked((int)profile.AudioSampleRate),
                        checked((int)profile.AudioChannelCount)));
            }

            WindowsMediaNative.BeginSinkWriter(sinkWriter);

            // Media types are retained by the SinkWriter once configured.
            ReleaseIfNonZero(ref audioInputType);
            ReleaseIfNonZero(ref audioOutputType);
            ReleaseIfNonZero(ref videoInputType);
            ReleaseIfNonZero(ref videoOutputType);

            long defaultFrameDurationTicks = Math.Max(
                1L,
                (long)Math.Round(
                    TimeSpan.TicksPerSecond *
                    ((double)profile.FrameRateDenominator / profile.FrameRateNumerator)));

            var videoSink = new WindowsDxgiComputeEncoderFrameSink(
                dawn,
                d3dDevice,
                sinkWriter,
                videoStream,
                profile.Width,
                profile.Height,
                defaultFrameDurationTicks);

            return new WindowsMfComputeHardwareEncoderSession(
                videoSink,
                audioSink,
                DescribeCapabilities(request, graph),
                d3dDevice,
                d3dContext,
                dxgiManager,
                sinkWriter,
                fullDestination,
                temporaryPath);
        }
        catch
        {
            ReleaseIfNonZero(ref audioInputType);
            ReleaseIfNonZero(ref audioOutputType);
            ReleaseIfNonZero(ref videoInputType);
            ReleaseIfNonZero(ref videoOutputType);
            WindowsMediaNative.Release(sinkWriter);
            WindowsMediaNative.Release(dxgiManager);
            WindowsMediaNative.Release(d3dContext);
            WindowsMediaNative.Release(d3dDevice);
            if (mfStarted)
            {
                WindowsMediaNative.ShutdownMediaFoundation();
            }
            if (comInitialized)
            {
                WindowsMediaNative.UninitializeCom();
            }
            TryDelete(temporaryPath);
            throw;
        }
    }

    private static void ReleaseIfNonZero(ref nint pointer)
    {
        if (pointer != 0)
        {
            WindowsMediaNative.Release(pointer);
            pointer = 0;
        }
    }

    private static TimeSpan ResolveDuration(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        if (graph.OutputNode.Duration > TimeSpan.Zero)
        {
            return graph.OutputNode.Duration;
        }

        long ticks = 0;
        for (int i = 0; i < request.Clips.Count; i++)
        {
            MediaCompositionExportClip clip = request.Clips[i];
            TimeSpan trimmed = clip.OriginalDuration - clip.TrimTimeFromStart - clip.TrimTimeFromEnd;
            if (trimmed > TimeSpan.Zero)
            {
                ticks = checked(ticks + trimmed.Ticks);
            }
        }
        return TimeSpan.FromTicks(ticks);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of temporary spool artifacts.
        }
    }

    private sealed class WindowsMfComputeHardwareEncoderSession : IMediaHardwareEncoderSession
    {
        private readonly WindowsDxgiComputeEncoderFrameSink _videoSink;
        private readonly WindowsMfComputeAudioEncoderSink? _audioSink;
        private readonly nint _d3dDevice;
        private readonly nint _d3dContext;
        private readonly nint _dxgiManager;
        private readonly nint _sinkWriter;
        private readonly string _destinationPath;
        private readonly string _temporaryPath;
        private bool _finalized;
        private bool _disposed;

        public WindowsMfComputeHardwareEncoderSession(
            WindowsDxgiComputeEncoderFrameSink videoSink,
            WindowsMfComputeAudioEncoderSink? audioSink,
            MediaCompositionExportCapabilities capabilities,
            nint d3dDevice,
            nint d3dContext,
            nint dxgiManager,
            nint sinkWriter,
            string destinationPath,
            string temporaryPath)
        {
            _videoSink = videoSink;
            _audioSink = audioSink;
            Capabilities = capabilities;
            _d3dDevice = d3dDevice;
            _d3dContext = d3dContext;
            _dxgiManager = dxgiManager;
            _sinkWriter = sinkWriter;
            _destinationPath = destinationPath;
            _temporaryPath = temporaryPath;
        }

        public IMediaGpuEncoderFrameSink VideoFrameSink => _videoSink;

        public IMediaAudioEncoderSink? AudioSink => _audioSink;

        public MediaCompositionExportCapabilities Capabilities { get; }

        public async ValueTask FinalizeAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finalized)
            {
                return;
            }

            if (_audioSink is not null)
            {
                await _audioSink.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            await _videoSink.DrainAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            WindowsMediaNative.FinalizeSinkWriter(_sinkWriter);
            await _videoSink.DrainAsync(cancellationToken).ConfigureAwait(false);
            File.Move(_temporaryPath, _destinationPath, overwrite: true);
            _finalized = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _audioSink?.Dispose();
            WindowsMediaNative.Release(_sinkWriter);
            _videoSink.Dispose();
            WindowsMediaNative.Release(_dxgiManager);
            WindowsMediaNative.Release(_d3dContext);
            WindowsMediaNative.Release(_d3dDevice);
            WindowsMediaNative.ShutdownMediaFoundation();
            WindowsMediaNative.UninitializeCom();
            if (!_finalized)
            {
                TryDelete(_temporaryPath);
            }
        }
    }

    private sealed class WindowsDxgiComputeEncoderFrameSink : IMediaGpuEncoderFrameSink
    {
        private const int RingSize = 3;
        private const uint MutexTimeoutMilliseconds = 10_000;

        private readonly object _gate = new();
        private readonly WgpuContext _context;
        private readonly nint _sinkWriter;
        private readonly uint _videoStream;
        private readonly long _frameDurationTicks;
        private readonly Slot[] _slots;
        private readonly Queue<Slot> _available = new(RingSize);
        private Exception? _callbackFailure;
        private int _outstandingTargets;
        private bool _disposed;
        private bool _resourcesReleased;

        public WindowsDxgiComputeEncoderFrameSink(
            DawnGpuContext dawn,
            nint d3dDevice,
            nint sinkWriter,
            uint videoStream,
            uint width,
            uint height,
            long frameDurationTicks)
        {
            _context = dawn.Context;
            _sinkWriter = sinkWriter;
            _videoStream = videoStream;
            _frameDurationTicks = frameDurationTicks;
            Width = width;
            Height = height;
            Capabilities = new MediaGpuEncoderFrameSinkCapabilities(
                backendId: DefaultFactoryId,
                videoPath: MediaCompositionExportVideoPath.NativeGpuSurface,
                textureFormat: TextureFormat.Bgra8Unorm,
                hardwareEncoderSurface: true,
                supportsExplicitPresentationTime: true,
                supportsGpuEffects: true,
                maximumFramesInFlight: RingSize);

            _slots = new Slot[RingSize];
            try
            {
                for (int i = 0; i < RingSize; i++)
                {
                    Slot slot = CreateSlot(dawn, d3dDevice, width, height);
                    _slots[i] = slot;
                    _available.Enqueue(slot);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public WgpuContext Context => _context;

        public uint Width { get; }

        public uint Height { get; }

        public MediaGpuEncoderFrameSinkCapabilities Capabilities { get; }

        public bool TryAcquireFrame(
            TimeSpan presentationTime,
            out IMediaGpuEncoderFrame frame)
        {
            if (presentationTime < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(presentationTime));
            }
            ObjectDisposedException.ThrowIf(_disposed, this);

            Slot slot;
            lock (_gate)
            {
                if (_callbackFailure is not null)
                {
                    throw new InvalidOperationException(
                        "Media Foundation could not return a tracked DXGI compute encoder target.",
                        _callbackFailure);
                }
                if (_available.Count == 0)
                {
                    frame = null!;
                    return false;
                }
                slot = _available.Dequeue();
            }

            if (!slot.Access.IsAccessActive)
            {
                slot.Access.BeginAccess(initialized: true);
            }

            frame = new FrameLease(this, slot, presentationTime);
            return true;
        }

        public ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            lock (_gate)
            {
                while (_outstandingTargets > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_callbackFailure is not null)
                    {
                        throw new InvalidOperationException(
                            "Media Foundation failed while draining tracked DXGI compute encoder targets.",
                            _callbackFailure);
                    }
                    Monitor.Wait(_gate, 10);
                }
            }
            return ValueTask.CompletedTask;
        }

        private void CompleteSlot(Slot slot, TimeSpan presentationTime, bool renderSucceeded)
        {
            if (!renderSucceeded || _disposed)
            {
                RecoverSlotBeforeTracking(slot);
                return;
            }

            bool registered = false;
            bool tracked = false;
            nint encodedSample = 0;
            try
            {
                slot.Access.EndAccess();
                if (!WindowsMediaNative.TryAcquireKeyedMutex(slot.KeyedMutex, MutexTimeoutMilliseconds))
                {
                    throw new TimeoutException(
                        "Timed out acquiring DXGI keyed mutex for compute encoder target.");
                }
                slot.MutexOwned = true;
                lock (_gate)
                {
                    _outstandingTargets++;
                    registered = true;
                }
                encodedSample = WindowsMediaNative.CreateTrackedDxgiSample(
                    slot.Texture,
                    presentationTime.Ticks,
                    _frameDurationTicks,
                    slot.Callback.NativePointer);
                tracked = true;
                WindowsMediaNative.WriteSinkSample(_sinkWriter, _videoStream, encodedSample);
            }
            finally
            {
                WindowsMediaNative.Release(encodedSample);
                if (!tracked)
                {
                    if (registered)
                    {
                        ReturnSlotFromCallback(slot);
                    }
                    else
                    {
                        RecoverSlotBeforeTracking(slot);
                    }
                }
            }
        }

        private void RecoverSlotBeforeTracking(Slot slot)
        {
            try
            {
                if (slot.MutexOwned)
                {
                    WindowsMediaNative.ReleaseKeyedMutex(slot.KeyedMutex);
                    slot.MutexOwned = false;
                }
                if (!slot.Access.IsAccessActive)
                {
                    slot.Access.BeginAccess(initialized: true);
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (!_disposed)
                    {
                        _available.Enqueue(slot);
                    }
                    Monitor.PulseAll(_gate);
                }
            }
        }

        private void ReturnSlotFromCallback(Slot slot)
        {
            bool releaseNow = false;
            try
            {
                if (slot.MutexOwned)
                {
                    WindowsMediaNative.ReleaseKeyedMutex(slot.KeyedMutex);
                    slot.MutexOwned = false;
                }
                slot.Access.BeginAccess(initialized: true);
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    _callbackFailure ??= ex;
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (_outstandingTargets > 0)
                    {
                        _outstandingTargets--;
                    }
                    if (!_disposed && _callbackFailure is null)
                    {
                        _available.Enqueue(slot);
                    }
                    releaseNow = _disposed && _outstandingTargets == 0;
                    Monitor.PulseAll(_gate);
                }
                if (releaseNow)
                {
                    ReleaseResources();
                }
            }
        }

        private Slot CreateSlot(
            DawnGpuContext dawn,
            nint d3dDevice,
            uint width,
            uint height)
        {
            nint texture = WindowsMediaNative.CreateSharedVideoTexture(
                d3dDevice,
                width,
                height,
                out nint sharedHandle,
                out nint keyedMutex);
            DawnExplicitSharedTextureAccess? access = null;
            try
            {
                var descriptor = new ProGpuExternalTextureDescriptor(
                    ProGpuExternalTextureHandleKind.DxgiSharedHandle,
                    sharedHandle,
                    width,
                    height,
                    TextureFormat.Bgra8Unorm,
                    TextureUsage.TextureBinding | TextureUsage.RenderAttachment,
                    GpuTextureAlphaMode.Straight,
                    IsInitialized: false)
                {
                    UsesKeyedMutex = true
                };
                var owner = new NoopOwner();
                if (!dawn.TryImportDxgiRenderTarget(in descriptor, owner, out access))
                {
                    owner.Dispose();
                    throw new NotSupportedException(
                        "The active Dawn D3D12 device cannot import a keyed-mutex DXGI render target.");
                }
                Slot? created = null;
                var callback = new WindowsMediaTrackedSampleCallback(() => ReturnSlotFromCallback(created!));
                created = new Slot(texture, sharedHandle, keyedMutex, access, callback);
                return created;
            }
            catch
            {
                access?.Dispose();
                WindowsMediaNative.Release(keyedMutex);
                WindowsMediaNative.CloseSharedHandle(sharedHandle);
                WindowsMediaNative.Release(texture);
                throw;
            }
        }

        public void Dispose()
        {
            bool releaseNow;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                releaseNow = _outstandingTargets == 0;
            }
            if (releaseNow)
            {
                ReleaseResources();
            }
        }

        private void ReleaseResources()
        {
            lock (_gate)
            {
                if (_resourcesReleased)
                {
                    return;
                }
                _resourcesReleased = true;
            }
            for (int i = 0; i < _slots.Length; i++)
            {
                Slot? slot = _slots[i];
                if (slot is null)
                {
                    continue;
                }
                slot.Callback.Dispose();
                slot.Access.Dispose();
                WindowsMediaNative.Release(slot.KeyedMutex);
                WindowsMediaNative.CloseSharedHandle(slot.SharedHandle);
                WindowsMediaNative.Release(slot.Texture);
            }
        }

        private sealed class Slot
        {
            public Slot(
                nint texture,
                nint sharedHandle,
                nint keyedMutex,
                DawnExplicitSharedTextureAccess access,
                WindowsMediaTrackedSampleCallback callback)
            {
                Texture = texture;
                SharedHandle = sharedHandle;
                KeyedMutex = keyedMutex;
                Access = access;
                Callback = callback;
            }

            public nint Texture { get; }
            public nint SharedHandle { get; }
            public nint KeyedMutex { get; }
            public DawnExplicitSharedTextureAccess Access { get; }
            public WindowsMediaTrackedSampleCallback Callback { get; }
            public bool MutexOwned { get; set; }
        }

        private sealed class FrameLease : MediaGpuEncoderFrame
        {
            private readonly WindowsDxgiComputeEncoderFrameSink _owner;
            private readonly Slot _slot;

            public FrameLease(
                WindowsDxgiComputeEncoderFrameSink owner,
                Slot slot,
                TimeSpan presentationTime)
                : base(slot.Access.Texture, presentationTime)
            {
                _owner = owner;
                _slot = slot;
            }

            protected override void CompleteCore(bool renderSucceeded) =>
                _owner.CompleteSlot(_slot, PresentationTime, renderSucceeded);
        }

        private sealed class NoopOwner : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private sealed class WindowsMfComputeAudioEncoderSink : IMediaAudioEncoderSink
    {
        private readonly nint _sinkWriter;
        private readonly uint _audioStream;
        private long[] _accumulatorScratch;
        private long _framesWritten;
        private bool _disposed;

        public WindowsMfComputeAudioEncoderSink(
            nint sinkWriter,
            uint audioStream,
            MediaAudioFormat format)
        {
            _sinkWriter = sinkWriter;
            _audioStream = audioStream;
            Format = format;
            _accumulatorScratch = new long[MediaComputeExportPipeline.AudioBlockFrames * format.ChannelCount];
        }

        public MediaAudioFormat Format { get; }

        public void WriteAudioBlock(
            ReadOnlySpan<float> interleavedSamples,
            int frameCount,
            TimeSpan presentationTime)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (frameCount <= 0)
            {
                return;
            }

            int sampleCount = checked(frameCount * Format.ChannelCount);
            if (interleavedSamples.Length < sampleCount)
            {
                throw new ArgumentException("Audio buffer is smaller than frameCount * ChannelCount.");
            }

            if (_accumulatorScratch.Length < sampleCount)
            {
                _accumulatorScratch = new long[sampleCount];
            }

            for (int i = 0; i < sampleCount; i++)
            {
                float clamped = Math.Clamp(interleavedSamples[i], -1f, 1f);
                _accumulatorScratch[i] = (long)MathF.Round(clamped * short.MaxValue);
            }

            long startTicks = (long)((Int128)_framesWritten * TimeSpan.TicksPerSecond / Format.SampleRate);
            long endFrames = checked(_framesWritten + frameCount);
            long endTicks = (long)((Int128)endFrames * TimeSpan.TicksPerSecond / Format.SampleRate);
            long durationTicks = Math.Max(1L, endTicks - startTicks);

            nint sample = WindowsMediaNative.CreatePcm16Sample(_accumulatorScratch.AsSpan(0, sampleCount));
            try
            {
                WindowsMediaNative.SetSampleTime(sample, startTicks);
                WindowsMediaNative.SetSampleDuration(sample, durationTicks);
                WindowsMediaNative.WriteSinkSample(_sinkWriter, _audioStream, sample);
                _framesWritten = endFrames;
            }
            finally
            {
                WindowsMediaNative.Release(sample);
            }
        }

        public ValueTask FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            _disposed = true;
        }
    }
}
