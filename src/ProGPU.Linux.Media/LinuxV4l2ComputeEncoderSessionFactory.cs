using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Media.Audio;
using ProGPU.Media.Containers;
using ProGPU.Media.Editing;
using Silk.NET.WebGPU;

namespace ProGPU.Linux.Media;

/// <summary>
/// Hardware-encoded Linux V4L2/GBM/DMA-BUF <see cref="IMediaHardwareEncoderSessionFactory"/>
/// for <see cref="MediaComputeTimelineExportProvider"/>.
/// </summary>
/// <remarks>
/// Converts each rendered WebGPU compute timeline RGBA output texture directly on
/// the GPU into a bounded GBM NV12 DMA-BUF ring (<see cref="LinuxWebGpuNv12EncoderFrameSink"/>),
/// transfers ownership with a SyncFD into <see cref="V4l2StatefulVideoEncoder"/>,
/// optionally encodes mixed retimed audio via <see cref="ILinuxAacEncoderFactory"/>,
/// and atomically commits an ISO-BMFF MP4 container without CPU video pixel readback.
/// </remarks>
public sealed class LinuxV4l2ComputeEncoderSessionFactory :
    IMediaHardwareEncoderSessionFactory
{
    public const string DefaultFactoryId = "progpu.linux.v4l2.compute-hardware-encoder";

    private readonly LinuxNativeMediaCapabilitySnapshot _capabilities;
    private readonly ILinuxAacEncoderFactory? _audioEncoderFactory;

    public LinuxV4l2ComputeEncoderSessionFactory(
        LinuxNativeMediaCapabilitySnapshot capabilities,
        int priority = 220,
        ILinuxAacEncoderFactory? audioEncoderFactory = null)
    {
        _capabilities = capabilities;
        Priority = priority;
        _audioEncoderFactory = audioEncoderFactory;
    }

    public string Id => DefaultFactoryId;

    public int Priority { get; }

    /// <summary>
    /// Creates a <see cref="MediaComputeTimelineExportProvider"/> backed by this
    /// Linux V4L2/GBM hardware encoder factory.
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
            OperatingSystem.IsLinux(),
            HasNativeTwoPlaneH264EncoderPath(),
            LinuxGbmNative.IsAvailable() &&
            LinuxV4l2PreciseMediaCompositionExportProvider.TryGetActiveVulkanDawnContext(out _),
            _audioEncoderFactory);
    }

    internal static bool CanCreateSessionCore(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph,
        bool isLinux,
        bool hasTwoPlaneH264Encoder,
        bool hasVulkanGbmGpu,
        ILinuxAacEncoderFactory? audioEncoderFactory)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        if (!isLinux ||
            !hasTwoPlaneH264Encoder ||
            !hasVulkanGbmGpu ||
            !request.HasComputeGraph ||
            string.IsNullOrWhiteSpace(request.DestinationPath) ||
            !string.Equals(
                request.EncodingProfile.ContainerSubtype,
                "MPEG4",
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                request.EncodingProfile.VideoSubtype,
                "H264",
                StringComparison.OrdinalIgnoreCase) ||
            request.EncodingProfile.Width == 0 ||
            request.EncodingProfile.Height == 0 ||
            (request.EncodingProfile.Width & 1u) != 0 ||
            (request.EncodingProfile.Height & 1u) != 0 ||
            request.EncodingProfile.VideoBitrate == 0 ||
            request.EncodingProfile.FrameRateNumerator == 0 ||
            request.EncodingProfile.FrameRateDenominator == 0)
        {
            return false;
        }

        if (request.EncodingProfile.AudioSubtype is not null)
        {
            if (audioEncoderFactory is null ||
                !string.Equals(
                    request.EncodingProfile.AudioSubtype,
                    "AAC",
                    StringComparison.OrdinalIgnoreCase) ||
                request.EncodingProfile.AudioBitrate == 0 ||
                request.EncodingProfile.AudioSampleRate is < 8_000 or > 65_535 ||
                request.EncodingProfile.AudioChannelCount is not (1u or 2u))
            {
                return false;
            }

            TimeSpan duration = ResolveDuration(request, graph);
            if (duration <= TimeSpan.Zero)
            {
                return false;
            }
            long totalAudioFrames = Math.Max(
                1L,
                (long)Math.Ceiling(duration.TotalSeconds * request.EncodingProfile.AudioSampleRate));
            var config = new LinuxAacEncoderConfiguration(
                request.EncodingProfile.AudioSampleRate,
                request.EncodingProfile.AudioChannelCount,
                request.EncodingProfile.AudioBitrate,
                totalAudioFrames);
            if (!audioEncoderFactory.CanEncode(in config))
            {
                return false;
            }
        }

        return true;
    }

    public MediaCompositionExportCapabilities DescribeCapabilities(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        MediaCompositionExportAudioPath audioPath =
            request.EncodingProfile.AudioSubtype is null
                ? MediaCompositionExportAudioPath.None
                : MediaCompositionExportAudioPath.CpuBuffer;

        return new MediaCompositionExportCapabilities(
            ProviderId: Id,
            VideoPath: MediaCompositionExportVideoPath.NativeGpuSurface,
            AudioPath: audioPath,
            HardwareVideoEncoderRequested: true,
            HardwareVideoEncoderGuaranteed: true,
            EffectsBakedOnGpu: true,
            Limitation: null);
    }

    public IMediaHardwareEncoderSession CreateSession(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(graph);

        if (!LinuxV4l2PreciseMediaCompositionExportProvider.TryGetActiveVulkanDawnContext(out DawnGpuContext? dawn) ||
            dawn is null)
        {
            throw new NotSupportedException(
                "Linux V4L2 compute timeline hardware export requires an active Vulkan Dawn WebGPU context.");
        }

        string encoderDevicePath = SelectTwoPlaneH264EncoderPath();
        TimeSpan duration = ResolveDuration(request, graph);
        if (duration <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "Cannot open a hardware export session for a zero-duration timeline.");
        }

        string fullDestination = Path.GetFullPath(request.DestinationPath);
        string destinationDirectory = Path.GetDirectoryName(fullDestination)
            ?? throw new InvalidOperationException("Destination path has no directory.");
        Directory.CreateDirectory(destinationDirectory);

        string token = Guid.NewGuid().ToString("N");
        string videoSpoolPath = Path.Combine(destinationDirectory, $".progpu-ct-v-{token}.h264");
        string? audioSpoolPath = request.EncodingProfile.AudioSubtype is not null
            ? Path.Combine(destinationDirectory, $".progpu-ct-a-{token}.aac")
            : null;
        string temporaryMp4Path = Path.Combine(destinationDirectory, $".progpu-ct-out-{token}.mp4");

        LinuxWebGpuNv12EncoderFrameSink? nv12Sink = null;
        V4l2StatefulVideoEncoder? videoEncoder = null;
        IsoBmffH264AccessUnitSpool? videoSpool = null;
        LinuxAacComputeAudioEncoderSink? audioSink = null;

        try
        {
            if (!LinuxWebGpuNv12EncoderFrameSink.TryCreate(
                    dawn,
                    request.EncodingProfile.Width,
                    request.EncodingProfile.Height,
                    out nv12Sink))
            {
                throw new NotSupportedException(
                    "No GBM allocation is renderable by the active Vulkan Dawn adapter and importable by V4L2.");
            }

            videoEncoder = new V4l2StatefulVideoEncoder(
                encoderDevicePath,
                request.EncodingProfile.Width,
                request.EncodingProfile.Height,
                request.EncodingProfile.VideoBitrate,
                request.EncodingProfile.FrameRateNumerator,
                request.EncodingProfile.FrameRateDenominator,
                multiPlaneInput: true);
            videoEncoder.Open();

            videoSpool = new IsoBmffH264AccessUnitSpool(
                videoSpoolPath,
                request.EncodingProfile.Width,
                request.EncodingProfile.Height,
                request.EncodingProfile.FrameRateNumerator,
                request.EncodingProfile.FrameRateDenominator);

            if (audioSpoolPath is not null)
            {
                if (_audioEncoderFactory is null)
                {
                    throw new NotSupportedException(
                        "Requested AAC compute timeline audio export requires an ILinuxAacEncoderFactory.");
                }
                long totalAudioFrames = Math.Max(
                    1L,
                    (long)Math.Ceiling(duration.TotalSeconds * request.EncodingProfile.AudioSampleRate));
                var audioConfig = new LinuxAacEncoderConfiguration(
                    request.EncodingProfile.AudioSampleRate,
                    request.EncodingProfile.AudioChannelCount,
                    request.EncodingProfile.AudioBitrate,
                    totalAudioFrames);
                audioSink = new LinuxAacComputeAudioEncoderSink(
                    audioSpoolPath,
                    audioConfig,
                    _audioEncoderFactory);
            }

            MediaCompositionExportCapabilities capabilities = DescribeCapabilities(request, graph);
            return new LinuxV4l2ComputeHardwareEncoderSession(
                dawn.Context,
                nv12Sink,
                videoEncoder,
                videoSpool,
                audioSink,
                capabilities,
                fullDestination,
                temporaryMp4Path,
                videoSpoolPath,
                audioSpoolPath,
                request.EncodingProfile.Width,
                request.EncodingProfile.Height);
        }
        catch
        {
            audioSink?.Dispose();
            videoSpool?.Dispose();
            videoEncoder?.Dispose();
            nv12Sink?.Dispose();
            TryDelete(videoSpoolPath);
            if (audioSpoolPath is not null)
            {
                TryDelete(audioSpoolPath);
            }
            TryDelete(temporaryMp4Path);
            throw;
        }
    }

    private bool HasNativeTwoPlaneH264EncoderPath()
    {
        foreach (LinuxVideoEncoderDevice device in _capabilities.VideoEncoders)
        {
            if (device.UsesMultiPlanarQueues &&
                device.SupportsStreaming &&
                device.SupportsDmaBufInput &&
                (device.Codecs & LinuxHardwareVideoCodec.H264) != 0 &&
                (device.InputFormats & LinuxRawVideoFormat.Nv12MultiPlanar) != 0)
            {
                return true;
            }
        }
        return false;
    }

    private string SelectTwoPlaneH264EncoderPath()
    {
        foreach (LinuxVideoEncoderDevice device in _capabilities.VideoEncoders)
        {
            if (device.UsesMultiPlanarQueues &&
                device.SupportsStreaming &&
                device.SupportsDmaBufInput &&
                (device.Codecs & LinuxHardwareVideoCodec.H264) != 0 &&
                (device.InputFormats & LinuxRawVideoFormat.Nv12MultiPlanar) != 0)
            {
                return device.Path;
            }
        }
        throw new NotSupportedException(
            "No streaming V4L2 H.264 encoder supports two-plane NV12 DMA-BUF input.");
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

    private sealed class LinuxV4l2ComputeHardwareEncoderSession : IMediaHardwareEncoderSession
    {
        private readonly LinuxV4l2GpuEncoderFrameSink _videoSink;
        private readonly LinuxAacComputeAudioEncoderSink? _audioSink;
        private readonly IsoBmffH264AccessUnitSpool _videoSpool;
        private readonly string _destinationPath;
        private readonly string _temporaryMp4Path;
        private readonly string _videoSpoolPath;
        private readonly string? _audioSpoolPath;
        private bool _finalized;
        private bool _disposed;

        public LinuxV4l2ComputeHardwareEncoderSession(
            WgpuContext context,
            LinuxWebGpuNv12EncoderFrameSink nv12Sink,
            V4l2StatefulVideoEncoder encoder,
            IsoBmffH264AccessUnitSpool videoSpool,
            LinuxAacComputeAudioEncoderSink? audioSink,
            MediaCompositionExportCapabilities capabilities,
            string destinationPath,
            string temporaryMp4Path,
            string videoSpoolPath,
            string? audioSpoolPath,
            uint width,
            uint height)
        {
            _videoSpool = videoSpool;
            _audioSink = audioSink;
            Capabilities = capabilities;
            _destinationPath = destinationPath;
            _temporaryMp4Path = temporaryMp4Path;
            _videoSpoolPath = videoSpoolPath;
            _audioSpoolPath = audioSpoolPath;
            _videoSink = new LinuxV4l2GpuEncoderFrameSink(
                context,
                nv12Sink,
                encoder,
                videoSpool,
                width,
                height);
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

            await _videoSink.FinishEncodingAsync(cancellationToken).ConfigureAwait(false);
            IsoBmffCompositionTrack? audioTrack = null;
            if (_audioSink is not null)
            {
                await _audioSink.FlushAsync(cancellationToken).ConfigureAwait(false);
                audioTrack = _audioSink.CompleteTrack();
            }

            IsoBmffCompositionPlan plan = _videoSpool.CreatePlan();
            if (audioTrack is not null)
            {
                plan = plan with { Audio = audioTrack };
            }

            await IsoBmffCompositionWriter.WriteAsync(
                plan,
                _temporaryMp4Path,
                progress: null,
                cancellationToken).ConfigureAwait(false);

            File.Move(_temporaryMp4Path, _destinationPath, overwrite: true);
            _finalized = true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _videoSink.Dispose();
            _audioSink?.Dispose();
            _videoSpool.Dispose();
            TryDelete(_videoSpoolPath);
            if (_audioSpoolPath is not null)
            {
                TryDelete(_audioSpoolPath);
            }
            if (!_finalized)
            {
                TryDelete(_temporaryMp4Path);
            }
        }
    }

    private sealed class LinuxV4l2GpuEncoderFrameSink : IMediaGpuEncoderFrameSink
    {
        private const int MaxFramesInFlight = GpuNv12Processor.MaxInFlightSlots;

        private readonly object _gate = new();
        private readonly WgpuContext _context;
        private readonly LinuxWebGpuNv12EncoderFrameSink _nv12Sink;
        private readonly V4l2StatefulVideoEncoder _encoder;
        private readonly IsoBmffH264AccessUnitSpool _spool;
        private readonly GpuTexture[] _renderTargets;
        private readonly Queue<int> _availableSlots;
        private int _outstandingFrames;
        private bool _encoderDraining;
        private bool _disposed;

        public LinuxV4l2GpuEncoderFrameSink(
            WgpuContext context,
            LinuxWebGpuNv12EncoderFrameSink nv12Sink,
            V4l2StatefulVideoEncoder encoder,
            IsoBmffH264AccessUnitSpool spool,
            uint width,
            uint height)
        {
            _context = context;
            _nv12Sink = nv12Sink;
            _encoder = encoder;
            _spool = spool;
            Width = width;
            Height = height;
            Capabilities = new MediaGpuEncoderFrameSinkCapabilities(
                backendId: DefaultFactoryId,
                videoPath: MediaCompositionExportVideoPath.NativeGpuSurface,
                textureFormat: TextureFormat.Rgba8Unorm,
                hardwareEncoderSurface: true,
                supportsExplicitPresentationTime: true,
                supportsGpuEffects: true,
                maximumFramesInFlight: MaxFramesInFlight);

            _renderTargets = new GpuTexture[MaxFramesInFlight];
            _availableSlots = new Queue<int>(MaxFramesInFlight);
            for (int i = 0; i < MaxFramesInFlight; i++)
            {
                _renderTargets[i] = new GpuTexture(
                    context,
                    width,
                    height,
                    TextureFormat.Rgba8Unorm,
                    TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.RenderAttachment,
                    $"LinuxV4l2 ComputeTarget {i}");
                _availableSlots.Enqueue(i);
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
            ObjectDisposedException.ThrowIf(_disposed, this);
            PumpEncoder();

            int slotIndex;
            lock (_gate)
            {
                if (_availableSlots.Count == 0 || !_encoder.CanQueueFrame)
                {
                    frame = null!;
                    return false;
                }
                slotIndex = _availableSlots.Dequeue();
                _outstandingFrames++;
            }

            frame = new FrameLease(this, slotIndex, _renderTargets[slotIndex], presentationTime);
            return true;
        }

        public ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            PumpEncoder();
            return ValueTask.CompletedTask;
        }

        public ValueTask FinishEncodingAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_encoderDraining)
            {
                _encoder.BeginDrain();
                _encoderDraining = true;
            }
            while (!_encoder.EndOfStreamReached)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PumpEncoder();
            }
            return ValueTask.CompletedTask;
        }

        private void CompleteSlot(int slotIndex, TimeSpan presentationTime, bool renderSucceeded)
        {
            try
            {
                if (renderSucceeded && !_disposed)
                {
                    GpuTexture texture = _renderTargets[slotIndex];
                    while (!_nv12Sink.TrySubmitRgbaTexture(texture, presentationTime, _encoder))
                    {
                        PumpEncoder();
                    }
                    PumpEncoder();
                }
            }
            finally
            {
                lock (_gate)
                {
                    _outstandingFrames--;
                    if (!_disposed)
                    {
                        _availableSlots.Enqueue(slotIndex);
                    }
                }
            }
        }

        private void PumpEncoder()
        {
            _encoder.Pump();
            while (_encoder.TryDequeueAccessUnit(out V4l2EncodedAccessUnit accessUnit))
            {
                using (accessUnit)
                {
                    _spool.Append(
                        accessUnit.Data,
                        accessUnit.PresentationTime,
                        accessUnit.IsKeyFrame);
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
            _encoder.Dispose();
            _nv12Sink.Dispose();
            for (int i = 0; i < _renderTargets.Length; i++)
            {
                _renderTargets[i].Dispose();
            }
        }

        private sealed class FrameLease : MediaGpuEncoderFrame
        {
            private readonly LinuxV4l2GpuEncoderFrameSink _owner;
            private readonly int _slotIndex;

            public FrameLease(
                LinuxV4l2GpuEncoderFrameSink owner,
                int slotIndex,
                GpuTexture texture,
                TimeSpan presentationTime)
                : base(texture, presentationTime)
            {
                _owner = owner;
                _slotIndex = slotIndex;
            }

            protected override void CompleteCore(bool renderSucceeded) =>
                _owner.CompleteSlot(_slotIndex, PresentationTime, renderSucceeded);
        }
    }

    private sealed class LinuxAacComputeAudioEncoderSink : IMediaAudioEncoderSink
    {
        private readonly LinuxAacAccessUnitSpool _spool;
        private readonly ILinuxAacEncoder _encoder;
        private readonly short[] _pcm16Scratch;
        private long _framesWritten;
        private bool _flushed;
        private bool _disposed;

        public LinuxAacComputeAudioEncoderSink(
            string spoolPath,
            LinuxAacEncoderConfiguration configuration,
            ILinuxAacEncoderFactory factory)
        {
            Format = new MediaAudioFormat(
                checked((int)configuration.SampleRate),
                checked((int)configuration.ChannelCount));
            _spool = new LinuxAacAccessUnitSpool(spoolPath, configuration);
            try
            {
                _encoder = factory.Create(in configuration, _spool)
                    ?? throw new InvalidOperationException(
                        "The Linux AAC encoder factory returned no encoder.");
            }
            catch
            {
                _spool.Dispose();
                throw;
            }
            _pcm16Scratch = new short[MediaComputeExportPipeline.AudioBlockFrames * Format.ChannelCount];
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

            short[] scratch = sampleCount <= _pcm16Scratch.Length
                ? _pcm16Scratch
                : new short[sampleCount];
            for (int i = 0; i < sampleCount; i++)
            {
                float clamped = Math.Clamp(interleavedSamples[i], -1f, 1f);
                scratch[i] = (short)MathF.Round(clamped * 32767f);
            }

            _encoder.EncodePcm16(_framesWritten, scratch.AsSpan(0, sampleCount));
            _framesWritten += frameCount;
        }

        public ValueTask FlushAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (!_flushed)
            {
                _encoder.Complete();
                _flushed = true;
            }
            return ValueTask.CompletedTask;
        }

        public IsoBmffCompositionTrack CompleteTrack() => _spool.CompleteTrack();

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _encoder.Dispose();
            _spool.Dispose();
        }
    }
}
