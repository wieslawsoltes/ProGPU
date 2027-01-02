using System.Diagnostics;
using ProGPU.Backend;
using ProGPU.Media.Audio;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Receives mixed, retimed float PCM audio blocks during a compute timeline export.
/// </summary>
public interface IMediaAudioEncoderSink : IDisposable
{
    MediaAudioFormat Format { get; }

    void WriteAudioBlock(
        ReadOnlySpan<float> interleavedSamples,
        int frameCount,
        TimeSpan presentationTime);

    ValueTask FlushAsync(CancellationToken cancellationToken);
}

/// <summary>
/// One transactional hardware-encoded export session backed by a native
/// <see cref="IMediaGpuEncoderFrameSink"/> and optional <see cref="IMediaAudioEncoderSink"/>.
/// </summary>
public interface IMediaHardwareEncoderSession : IDisposable
{
    IMediaGpuEncoderFrameSink VideoFrameSink { get; }

    IMediaAudioEncoderSink? AudioSink { get; }

    MediaCompositionExportCapabilities Capabilities { get; }

    /// <summary>
    /// Drains pending codec queues and atomically commits the finalized output container.
    /// </summary>
    ValueTask FinalizeAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Pluggable platform factory that opens a hardware-encoded export session
/// (for example Windows DXGI/Media Foundation, Linux V4L2/GBM, Apple AVAssetWriter,
/// or Android MediaCodec) for a <see cref="MediaCompositionExportRequest"/>.
/// </summary>
public interface IMediaHardwareEncoderSessionFactory
{
    string Id { get; }

    int Priority { get; }

    bool CanCreateSession(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph);

    MediaCompositionExportCapabilities DescribeCapabilities(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph);

    IMediaHardwareEncoderSession CreateSession(
        MediaCompositionExportRequest request,
        CompiledMediaComputeGraph graph);
}

/// <summary>
/// Aggregated telemetry and completion diagnostics from a compute timeline export run.
/// </summary>
public readonly record struct MediaComputeExportReport(
    MediaCompositionExportFailure Failure,
    MediaCompositionExportCapabilities Capabilities,
    long VideoFramesRendered,
    long AudioFramesEncoded,
    long BackpressureDrainCount,
    int TotalLutGradePasses,
    int TotalOpticalFlowEstimations,
    int TotalOpticalFlowCacheHits,
    int TotalVectorOverlayDraws,
    TimeSpan TimelineDuration,
    TimeSpan ElapsedWallTime);

/// <summary>
/// Drives frame-accurate, rational-clock GPU compute timeline export into any
/// <see cref="IMediaGpuEncoderFrameSink"/> (hardware encoder surface ring) and
/// optional <see cref="IMediaAudioEncoderSink"/> without CPU pixel readback.
/// </summary>
public static class MediaComputeExportPipeline
{
    public const int AudioBlockFrames = 1024;
    private const int MaxAcquireRetriesPerFrame = 64;

    /// <summary>
    /// Executes a complete hardware-encoded export of <paramref name="graph"/>
    /// into <paramref name="session"/> using <paramref name="engine"/>.
    /// </summary>
    public static async ValueTask<MediaComputeExportReport> ExportAsync(
        MediaComputeTimelineEngine engine,
        CompiledMediaComputeGraph graph,
        IMediaHardwareEncoderSession session,
        MediaCompositionEncodingProfile profile,
        TimeSpan duration,
        IMediaComputeVideoSourceResolver? videoResolver = null,
        IMediaComputeAudioSourceResolver? audioResolver = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(profile);
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration));
        }
        if (profile.FrameRateNumerator == 0 || profile.FrameRateDenominator == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(profile), "Encoding profile frame rate must be non-zero.");
        }
        if (!ReferenceEquals(engine.Context, session.VideoFrameSink.Context))
        {
            throw new InvalidOperationException(
                "Compute timeline export requires the engine and hardware encoder frame sink to share one WebGPU context.");
        }

        long startWall = Stopwatch.GetTimestamp();
        IMediaGpuEncoderFrameSink videoSink = session.VideoFrameSink;
        IMediaAudioEncoderSink? audioSink = session.AudioSink;

        long totalVideoFrames = ComputeTotalFrameCount(
            duration,
            profile.FrameRateNumerator,
            profile.FrameRateDenominator);
        long videoFramesRendered = 0;
        long audioFramesEncoded = 0;
        long drainCount = 0;
        int totalLutPasses = 0;
        int totalFlowEstimations = 0;
        int totalFlowCacheHits = 0;
        int totalVectorDraws = 0;

        float[]? audioScratch = audioSink is not null
            ? new float[AudioBlockFrames * audioSink.Format.ChannelCount]
            : null;
        long totalAudioFrames = audioSink is not null
            ? Math.Max(1L, (long)Math.Ceiling(duration.TotalSeconds * audioSink.Format.SampleRate))
            : 0L;

        for (long frameIndex = 0; frameIndex < totalVideoFrames; frameIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Exact rational frame timestamp with zero cumulative NTSC drift
            long ptsTicks = ComputeRationalPresentationTicks(
                frameIndex,
                profile.FrameRateNumerator,
                profile.FrameRateDenominator);
            TimeSpan pts = TimeSpan.FromTicks(ptsTicks);

            IMediaGpuEncoderFrame? encoderFrame = null;
            for (int attempt = 0; attempt < MaxAcquireRetriesPerFrame; attempt++)
            {
                if (videoSink.TryAcquireFrame(pts, out IMediaGpuEncoderFrame acquired))
                {
                    encoderFrame = acquired;
                    break;
                }
                drainCount++;
                await videoSink.DrainAsync(cancellationToken).ConfigureAwait(false);
            }

            if (encoderFrame is null)
            {
                throw new TimeoutException(
                    $"Hardware encoder sink '{videoSink.Capabilities.BackendId}' remained backpressured after {MaxAcquireRetriesPerFrame} drain cycles.");
            }

            bool renderSucceeded = false;
            try
            {
                MediaComputeFrameMetrics metrics = engine.RenderToEncoderFrame(
                    graph,
                    pts,
                    encoderFrame,
                    videoResolver);
                totalLutPasses += metrics.LutGradePasses;
                totalFlowEstimations += metrics.OpticalFlowEstimations;
                totalFlowCacheHits += metrics.OpticalFlowCacheHits;
                totalVectorDraws += metrics.VectorOverlayDraws;
                renderSucceeded = true;
                encoderFrame.Complete(renderSucceeded: true);
                videoFramesRendered++;
            }
            catch
            {
                if (!renderSucceeded && !encoderFrame.IsCompleted)
                {
                    encoderFrame.Dispose();
                }
                throw;
            }

            // Interleave synchronized audio blocks up to the current video presentation timestamp
            if (audioSink is not null && audioScratch is not null)
            {
                MediaAudioFormat audioFormat = audioSink.Format;
                long targetAudioFrame = Math.Min(
                    totalAudioFrames,
                    (long)Math.Ceiling((pts.TotalSeconds + (double)profile.FrameRateDenominator / profile.FrameRateNumerator) * audioFormat.SampleRate));
                while (audioFramesEncoded < targetAudioFrame)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int blockFrames = (int)Math.Min(AudioBlockFrames, targetAudioFrame - audioFramesEncoded);
                    TimeSpan audioPts = TimeSpan.FromTicks(
                        (long)Math.Round(audioFramesEncoded * ((double)TimeSpan.TicksPerSecond / audioFormat.SampleRate)));
                    Span<float> blockSpan = audioScratch.AsSpan(0, blockFrames * audioFormat.ChannelCount);
                    engine.RenderAudioBlock(graph, audioPts, blockSpan, audioFormat, audioResolver);
                    audioSink.WriteAudioBlock(blockSpan, blockFrames, audioPts);
                    audioFramesEncoded += blockFrames;
                }
            }

            progress?.Report(Math.Min(99d, 100d * (frameIndex + 1) / totalVideoFrames));
        }

        // Flush any trailing audio samples covering the final frame duration
        if (audioSink is not null && audioScratch is not null)
        {
            MediaAudioFormat audioFormat = audioSink.Format;
            while (audioFramesEncoded < totalAudioFrames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int blockFrames = (int)Math.Min(AudioBlockFrames, totalAudioFrames - audioFramesEncoded);
                TimeSpan audioPts = TimeSpan.FromTicks(
                    (long)Math.Round(audioFramesEncoded * ((double)TimeSpan.TicksPerSecond / audioFormat.SampleRate)));
                Span<float> blockSpan = audioScratch.AsSpan(0, blockFrames * audioFormat.ChannelCount);
                engine.RenderAudioBlock(graph, audioPts, blockSpan, audioFormat, audioResolver);
                audioSink.WriteAudioBlock(blockSpan, blockFrames, audioPts);
                audioFramesEncoded += blockFrames;
            }
            await audioSink.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        await videoSink.DrainAsync(cancellationToken).ConfigureAwait(false);
        await session.FinalizeAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(100d);

        TimeSpan elapsed = TimeSpan.FromSeconds(
            (Stopwatch.GetTimestamp() - startWall) / (double)Stopwatch.Frequency);
        return new MediaComputeExportReport(
            MediaCompositionExportFailure.None,
            session.Capabilities,
            videoFramesRendered,
            audioFramesEncoded,
            drainCount,
            totalLutPasses,
            totalFlowEstimations,
            totalFlowCacheHits,
            totalVectorDraws,
            duration,
            elapsed);
    }

    public static long ComputeTotalFrameCount(
        TimeSpan duration,
        uint frameRateNumerator,
        uint frameRateDenominator)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 0;
        }
        double exact = duration.TotalSeconds * ((double)frameRateNumerator / frameRateDenominator);
        return Math.Max(1L, (long)Math.Ceiling(exact - 1e-9));
    }

    public static long ComputeRationalPresentationTicks(
        long frameIndex,
        uint frameRateNumerator,
        uint frameRateDenominator)
    {
        if (frameIndex <= 0)
        {
            return 0L;
        }
        // 128-bit integer arithmetic avoids overflow and eliminates cumulative NTSC drift
        Int128 numerator = (Int128)frameIndex * TimeSpan.TicksPerSecond * frameRateDenominator;
        Int128 rounded = (numerator + frameRateNumerator / 2) / frameRateNumerator;
        return checked((long)rounded);
    }
}

/// <summary>
/// Pluggable <see cref="IMediaCompositionExportProvider"/> and
/// <see cref="IMediaCompositionExportCapabilityProvider"/> that executes GPU
/// compute timeline graphs (LUT grading, optical-flow retiming, keyframed
/// <see cref="ProGPU.Vector"/> overlays, and synchronized audio) through
/// registered <see cref="IMediaHardwareEncoderSessionFactory"/> backends.
/// </summary>
public sealed class MediaComputeTimelineExportProvider :
    IMediaCompositionExportProvider,
    IMediaCompositionExportCapabilityProvider
{
    public const string DefaultProviderId = "progpu.compute-timeline.hardware-export";

    private readonly IMediaHardwareEncoderSessionFactory _sessionFactory;
    private readonly Func<MediaCompositionExportRequest, IMediaComputeVideoSourceResolver?>? _videoResolverFactory;
    private readonly Func<MediaCompositionExportRequest, IMediaComputeAudioSourceResolver?>? _audioResolverFactory;

    public MediaComputeTimelineExportProvider(
        IMediaHardwareEncoderSessionFactory sessionFactory,
        int priority = 200,
        Func<MediaCompositionExportRequest, IMediaComputeVideoSourceResolver?>? videoResolverFactory = null,
        Func<MediaCompositionExportRequest, IMediaComputeAudioSourceResolver?>? audioResolverFactory = null)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        Priority = priority;
        _videoResolverFactory = videoResolverFactory;
        _audioResolverFactory = audioResolverFactory;
    }

    public string Id => $"{DefaultProviderId}:{_sessionFactory.Id}";

    public int Priority { get; }

    public MediaComputeExportReport? LastReport { get; private set; }

    public bool CanRender(MediaCompositionExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.HasComputeGraph ||
            request.EncodingProfile.Width == 0 ||
            request.EncodingProfile.Height == 0 ||
            request.EncodingProfile.FrameRateNumerator == 0 ||
            request.EncodingProfile.FrameRateDenominator == 0)
        {
            return false;
        }

        if (!TryResolveCompiledGraph(request, out CompiledMediaComputeGraph? graph) || graph is null)
        {
            return false;
        }

        return _sessionFactory.CanCreateSession(request, graph);
    }

    public MediaCompositionExportCapabilities GetCapabilities(MediaCompositionExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!TryResolveCompiledGraph(request, out CompiledMediaComputeGraph? graph) ||
            graph is null ||
            !_sessionFactory.CanCreateSession(request, graph))
        {
            throw new ArgumentException(
                "The export request is not supported by this compute timeline provider.",
                nameof(request));
        }

        return _sessionFactory.DescribeCapabilities(request, graph);
    }

    public async ValueTask<MediaCompositionExportFailure> RenderAsync(
        MediaCompositionExportRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryResolveCompiledGraph(request, out CompiledMediaComputeGraph? graph) ||
            graph is null ||
            !_sessionFactory.CanCreateSession(request, graph))
        {
            return MediaCompositionExportFailure.InvalidProfile;
        }

        TimeSpan duration = ResolveExportDuration(request, graph);
        if (duration <= TimeSpan.Zero)
        {
            return MediaCompositionExportFailure.InvalidProfile;
        }

        using IMediaHardwareEncoderSession session = _sessionFactory.CreateSession(request, graph);
        using var engine = new MediaComputeTimelineEngine(session.VideoFrameSink.Context);
        IMediaComputeVideoSourceResolver? videoResolver = _videoResolverFactory?.Invoke(request);
        IMediaComputeAudioSourceResolver? audioResolver = _audioResolverFactory?.Invoke(request);

        try
        {
            MediaComputeExportReport report = await MediaComputeExportPipeline.ExportAsync(
                engine,
                graph,
                session,
                request.EncodingProfile,
                duration,
                videoResolver,
                audioResolver,
                progress,
                cancellationToken).ConfigureAwait(false);
            LastReport = report;
            return report.Failure;
        }
        finally
        {
            (videoResolver as IDisposable)?.Dispose();
            (audioResolver as IDisposable)?.Dispose();
        }
    }

    private static bool TryResolveCompiledGraph(
        MediaCompositionExportRequest request,
        out CompiledMediaComputeGraph? compiled)
    {
        if (request.ComputeGraphSnapshot is CompiledMediaComputeGraph existing)
        {
            compiled = existing;
            return true;
        }
        if (!string.IsNullOrEmpty(request.ComputeGraphPayload))
        {
            try
            {
                MediaComputeGraph parsed = MediaComputeGraphSerializer.Deserialize(request.ComputeGraphPayload);
                compiled = parsed.Compile();
                return true;
            }
            catch
            {
                compiled = null;
                return false;
            }
        }
        compiled = null;
        return false;
    }

    private static TimeSpan ResolveExportDuration(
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
}

/// <summary>
/// <see cref="IMediaCompositionThumbnailProvider"/> rendering GPU-graded,
/// optical-flow-retimed, <see cref="ProGPU.Vector"/>-overlaid thumbnails
/// encoded via <see cref="MediaPngEncoder"/>.
/// </summary>
public sealed unsafe class MediaComputeTimelineThumbnailProvider :
    IMediaCompositionThumbnailProvider
{
    public const string DefaultProviderId = "progpu.compute-timeline.thumbnails";

    private readonly Func<WgpuContext> _contextProvider;
    private readonly Func<MediaCompositionExportRequest, IMediaComputeVideoSourceResolver?>? _videoResolverFactory;

    public MediaComputeTimelineThumbnailProvider(
        Func<WgpuContext> contextProvider,
        int priority = 200,
        Func<MediaCompositionExportRequest, IMediaComputeVideoSourceResolver?>? videoResolverFactory = null)
    {
        _contextProvider = contextProvider ?? throw new ArgumentNullException(nameof(contextProvider));
        Priority = priority;
        _videoResolverFactory = videoResolverFactory;
    }

    public string Id => DefaultProviderId;

    public int Priority { get; }

    public bool CanRender(MediaCompositionThumbnailRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Composition.HasComputeGraph &&
               request.PixelWidth > 0 &&
               request.PixelHeight > 0;
    }

    public ValueTask<IReadOnlyList<MediaCompositionThumbnail>> RenderAsync(
        MediaCompositionThumbnailRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        CompiledMediaComputeGraph compiled = request.Composition.ComputeGraphSnapshot as CompiledMediaComputeGraph
            ?? MediaComputeGraphSerializer.Deserialize(request.Composition.ComputeGraphPayload!).Compile();

        WgpuContext context = _contextProvider();
        using var engine = new MediaComputeTimelineEngine(context);
        using var target = new GpuTexture(
            context,
            request.PixelWidth,
            request.PixelHeight,
            TextureFormat.Rgba8Unorm,
            TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "ComputeTimeline Thumbnail Target");
        using var readback = new GpuTextureReadbackBuffer(context);

        IMediaComputeVideoSourceResolver? resolver = _videoResolverFactory?.Invoke(request.Composition);
        try
        {
            int width = checked((int)request.PixelWidth);
            int height = checked((int)request.PixelHeight);
            int stride = checked(width * 4);
            byte[] pixelBuffer = new byte[checked(stride * height)];
            var results = new MediaCompositionThumbnail[request.Positions.Count];

            for (int index = 0; index < request.Positions.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                engine.RenderFrame(compiled, request.Positions[index], target, resolver);
                target.ReadPixels(pixelBuffer, readback);
                byte[] png = MediaPngEncoder.Encode(
                    pixelBuffer,
                    request.PixelWidth,
                    request.PixelHeight,
                    checked((uint)stride),
                    MediaPngPixelOrder.Rgba);
                results[index] = new MediaCompositionThumbnail(
                    png,
                    "image/png",
                    request.PixelWidth,
                    request.PixelHeight);
            }

            return ValueTask.FromResult<IReadOnlyList<MediaCompositionThumbnail>>(
                Array.AsReadOnly(results));
        }
        finally
        {
            (resolver as IDisposable)?.Dispose();
        }
    }
}
