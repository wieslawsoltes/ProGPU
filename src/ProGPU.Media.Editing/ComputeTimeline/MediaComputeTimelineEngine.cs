using System.Diagnostics;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Media.Audio;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Editing;

/// <summary>
/// Resolves decoded video source frames as WebGPU textures for
/// <see cref="MediaVideoSourceNode"/> instances during compute graph evaluation.
/// </summary>
public interface IMediaComputeVideoSourceResolver
{
    /// <summary>
    /// Attempts to supply a GPU texture for <paramref name="node"/> at
    /// <paramref name="sourceTime"/> (and discrete <paramref name="frameIndex"/>).
    /// Returning false causes the engine to render <see cref="MediaVideoSourceNode.SolidArgbColor"/>
    /// if configured, or transparent black.
    /// </summary>
    bool TryResolveVideoFrame(
        MediaVideoSourceNode node,
        TimeSpan sourceTime,
        long frameIndex,
        WgpuContext context,
        uint targetWidth,
        uint targetHeight,
        out GpuTexture? texture);
}

/// <summary>
/// Resolves source float PCM audio samples for <see cref="MediaAudioSourceNode"/>
/// instances during synchronized audio timeline evaluation.
/// </summary>
public interface IMediaComputeAudioSourceResolver
{
    /// <summary>
    /// Attempts to resolve a contiguous interleaved float PCM source clip buffer
    /// (with its sample rate and channel count) for <paramref name="node"/>.
    /// </summary>
    bool TryResolveAudioSource(
        MediaAudioSourceNode node,
        out ReadOnlyMemory<float> interleavedSamples,
        out MediaAudioFormat sourceFormat);
}

/// <summary>
/// Per-frame execution telemetry captured by <see cref="MediaComputeTimelineEngine"/>.
/// </summary>
public readonly record struct MediaComputeFrameMetrics(
    int ExecutedSteps,
    int TransientVideoTextureSlots,
    int LutGradePasses,
    int OpticalFlowWarpPasses,
    int OpticalFlowEstimations,
    int OpticalFlowCacheHits,
    int VectorOverlayDraws,
    int CompositePasses,
    int BlurPasses,
    double ElapsedMilliseconds);

/// <summary>
/// In-memory video source resolver for testing, procedural frame sequences, and
/// pre-uploaded GPU frame buffers.
/// </summary>
public sealed class MemoryComputeVideoSourceResolver : IMediaComputeVideoSourceResolver
{
    private readonly Dictionary<string, Func<TimeSpan, long, WgpuContext, uint, uint, GpuTexture?>> _providers =
        new(StringComparer.Ordinal);

    public MemoryComputeVideoSourceResolver RegisterFrames(
        string nodeIdOrSourceKey,
        IReadOnlyList<GpuTexture> frames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeIdOrSourceKey);
        ArgumentNullException.ThrowIfNull(frames);
        if (frames.Count == 0)
        {
            throw new ArgumentException("Frame sequence cannot be empty.", nameof(frames));
        }

        _providers[nodeIdOrSourceKey] = (_, frameIndex, _, _, _) =>
        {
            int clamped = (int)Math.Clamp(frameIndex, 0L, frames.Count - 1);
            return frames[clamped];
        };
        return this;
    }

    public MemoryComputeVideoSourceResolver RegisterProvider(
        string nodeIdOrSourceKey,
        Func<TimeSpan, long, WgpuContext, uint, uint, GpuTexture?> provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeIdOrSourceKey);
        ArgumentNullException.ThrowIfNull(provider);
        _providers[nodeIdOrSourceKey] = provider;
        return this;
    }

    public bool TryResolveVideoFrame(
        MediaVideoSourceNode node,
        TimeSpan sourceTime,
        long frameIndex,
        WgpuContext context,
        uint targetWidth,
        uint targetHeight,
        out GpuTexture? texture)
    {
        if (_providers.TryGetValue(node.Id, out var byId) ||
            (node.SourceKey is not null && _providers.TryGetValue(node.SourceKey, out byId)) ||
            (node.SourceUri is not null && _providers.TryGetValue(node.SourceUri.AbsoluteUri, out byId)))
        {
            texture = byId(sourceTime, frameIndex, context, targetWidth, targetHeight);
            return texture is not null;
        }
        texture = null;
        return false;
    }
}

/// <summary>
/// In-memory float PCM audio source resolver supporting synchronized retiming and mixing.
/// </summary>
public sealed class MemoryComputeAudioSourceResolver : IMediaComputeAudioSourceResolver
{
    private readonly Dictionary<string, (ReadOnlyMemory<float> Samples, MediaAudioFormat Format)> _sources =
        new(StringComparer.Ordinal);

    public MemoryComputeAudioSourceResolver RegisterAudio(
        string nodeIdOrSourceKey,
        ReadOnlyMemory<float> interleavedSamples,
        MediaAudioFormat format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeIdOrSourceKey);
        _sources[nodeIdOrSourceKey] = (interleavedSamples, format);
        return this;
    }

    public bool TryResolveAudioSource(
        MediaAudioSourceNode node,
        out ReadOnlyMemory<float> interleavedSamples,
        out MediaAudioFormat sourceFormat)
    {
        if (_sources.TryGetValue(node.Id, out var entry) ||
            (node.SourceKey is not null && _sources.TryGetValue(node.SourceKey, out entry)) ||
            (node.SourceUri is not null && _sources.TryGetValue(node.SourceUri.AbsoluteUri, out entry)))
        {
            interleavedSamples = entry.Samples;
            sourceFormat = entry.Format;
            return true;
        }
        interleavedSamples = ReadOnlyMemory<float>.Empty;
        sourceFormat = default;
        return false;
    }
}

/// <summary>
/// Real-time GPU-accelerated Audio/Video Compute Timeline execution engine.
/// Evaluates a <see cref="CompiledMediaComputeGraph"/> on WebGPU using pooled
/// transient textures (via compiler live-range slot aliasing), cached 3D LUT
/// textures, multi-scale bidirectional optical-flow retiming, shared
/// <see cref="ProGPU.Vector.PathAtlas"/> vector overlays, and synchronized
/// retimed float PCM audio mixing.
/// </summary>
public sealed unsafe class MediaComputeTimelineEngine : IDisposable
{
    private readonly WgpuContext _context;
    private readonly MediaLutGradeGpuExecutor _lutExecutor;
    private readonly MediaOpticalFlowGpuExecutor _opticalFlowExecutor;
    private readonly MediaVectorOverlayGpuRenderer _vectorRenderer;
    private readonly MediaCompositeGpuExecutor _compositeExecutor;

    private uint _poolWidth;
    private uint _poolHeight;
    private GpuTexture[] _videoSlotPool = [];
    private GpuTexture? _retimeScratchA;
    private GpuTexture? _retimeScratchB;
    private (string NodeId, long FrameIndex)? _retimeCacheKeyA;
    private (string NodeId, long FrameIndex)? _retimeCacheKeyB;
    private float[] _audioMixScratch = [];
    private bool _disposed;

    public MediaComputeTimelineEngine(
        WgpuContext context,
        PathAtlas? sharedPathAtlas = null,
        uint vectorAtlasSize = 2048)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _lutExecutor = new MediaLutGradeGpuExecutor(_context);
        try
        {
            _opticalFlowExecutor = new MediaOpticalFlowGpuExecutor(_context);
            _vectorRenderer = new MediaVectorOverlayGpuRenderer(_context, sharedPathAtlas, vectorAtlasSize);
            _compositeExecutor = new MediaCompositeGpuExecutor(_context);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public WgpuContext Context => _context;

    public PathAtlas SharedVectorPathAtlas => _vectorRenderer.PathAtlas;

    public MediaLutGradeGpuExecutor LutExecutor => _lutExecutor;

    public MediaOpticalFlowGpuExecutor OpticalFlowExecutor => _opticalFlowExecutor;

    public MediaVectorOverlayGpuRenderer VectorOverlayRenderer => _vectorRenderer;

    /// <summary>
    /// Evaluates the complete video compute DAG at <paramref name="timelinePosition"/>
    /// and writes the resulting RGBA8 frame into <paramref name="destination"/>.
    /// </summary>
    public MediaComputeFrameMetrics RenderFrame(
        CompiledMediaComputeGraph graph,
        TimeSpan timelinePosition,
        GpuTexture destination,
        IMediaComputeVideoSourceResolver? sourceResolver = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (timelinePosition < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timelinePosition));
        }
        ObjectDisposedException.ThrowIf(destination.IsDisposed, destination);
        if (!ReferenceEquals(destination.Context, _context))
        {
            throw new ArgumentException("Destination texture must belong to the engine's WebGPU context.", nameof(destination));
        }

        long startTimestamp = Stopwatch.GetTimestamp();
        uint width = destination.Width;
        uint height = destination.Height;
        int neededSlots = Math.Max(2, graph.RequiredVideoTextureSlots);
        EnsureVideoPool(width, height, neededSlots);

        int lutPasses = 0;
        int flowWarps = 0;
        int vectorDraws = 0;
        int compositePasses = 0;
        int blurPasses = 0;
        int flowEstBefore = _opticalFlowExecutor.FlowEstimationCount;
        int flowHitBefore = _opticalFlowExecutor.FlowCacheHitCount;

        GpuTexture?[] stepOutputs = new GpuTexture?[graph.Steps.Count];
        GpuTexture?[] stepFlowOutputs = new GpuTexture?[graph.Steps.Count];

        // Identify steps that are consumed ONLY by a MediaOpticalFlowRetimeNode
        // so we avoid redundant unretimed evaluation before optical-flow bracketing.
        bool[] deferredForOpticalFlow = ComputeDeferredOpticalFlowSources(graph);

        for (int index = 0; index < graph.Steps.Count; index++)
        {
            CompiledMediaComputeStep step = graph.Steps[index];
            if (deferredForOpticalFlow[index])
            {
                continue;
            }

            switch (step.Node)
            {
                case MediaVideoSourceNode sourceNode:
                {
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    RenderVideoSourceAtTime(sourceNode, timelinePosition, slot, sourceResolver);
                    stepOutputs[index] = slot;
                    break;
                }

                case MediaOpticalFlowRetimeNode retimeNode:
                {
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    int upstreamIndex = step.InputStepByPort[MediaOpticalFlowRetimeNode.VideoInputPort];
                    CompiledMediaComputeStep upstreamStep = graph.Steps[upstreamIndex];

                    if (retimeNode.IsBypassed)
                    {
                        GpuTexture direct = EvaluateUpstreamAtTime(
                            graph,
                            upstreamStep,
                            timelinePosition,
                            slot,
                            sourceResolver);
                        if (!ReferenceEquals(direct, slot))
                        {
                            _compositeExecutor.Copy(direct, slot);
                        }
                        stepOutputs[index] = slot;
                        break;
                    }

                    (uint fpsNum, uint fpsDen, TimeSpan? durationLimit) = ResolveUpstreamTiming(graph, upstreamStep);
                    RetimingSample sample = retimeNode.RetimingCurve.SampleFrames(
                        timelinePosition,
                        fpsNum,
                        fpsDen,
                        durationLimit);

                    TimeSpan timeA = FrameIndexToTime(sample.FrameIndexA, fpsNum, fpsDen);
                    TimeSpan timeB = FrameIndexToTime(sample.FrameIndexB, fpsNum, fpsDen);

                    if (sample.FrameIndexA == sample.FrameIndexB || sample.BlendAlpha <= 1e-5f)
                    {
                        GpuTexture frameA = ResolveBracketingFrame(
                            graph,
                            upstreamStep,
                            timeA,
                            sample.FrameIndexA,
                            slotIndex: 0,
                            sourceResolver);
                        _compositeExecutor.Copy(frameA, slot);
                        stepOutputs[index] = slot;
                    }
                    else if (sample.BlendAlpha >= 1f - 1e-5f && retimeNode.Mode != OpticalFlowRetimeMode.VisualizeFlow)
                    {
                        GpuTexture frameB = ResolveBracketingFrame(
                            graph,
                            upstreamStep,
                            timeB,
                            sample.FrameIndexB,
                            slotIndex: 1,
                            sourceResolver);
                        _compositeExecutor.Copy(frameB, slot);
                        stepOutputs[index] = slot;
                    }
                    else
                    {
                        GpuTexture frameA = ResolveBracketingFrame(
                            graph,
                            upstreamStep,
                            timeA,
                            sample.FrameIndexA,
                            slotIndex: 0,
                            sourceResolver);
                        GpuTexture frameB = ResolveBracketingFrame(
                            graph,
                            upstreamStep,
                            timeB,
                            sample.FrameIndexB,
                            slotIndex: 1,
                            sourceResolver);

                        GpuTexture? flowField = _opticalFlowExecutor.SynthesizeFrame(
                            frameA,
                            frameB,
                            slot,
                            sample.BlendAlpha,
                            retimeNode.Mode,
                            retimeNode.Quality);
                        stepOutputs[index] = slot;
                        stepFlowOutputs[index] = flowField;
                        flowWarps++;
                    }
                    break;
                }

                case MediaColorGradeNode gradeNode:
                {
                    GpuTexture inputTex = stepOutputs[step.InputStepByPort[MediaColorGradeNode.VideoInputPort]]!;
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    if (gradeNode.IsBypassed)
                    {
                        _compositeExecutor.Copy(inputTex, slot);
                    }
                    else
                    {
                        _lutExecutor.Execute(inputTex, slot, gradeNode, timelinePosition);
                        lutPasses++;
                    }
                    stepOutputs[index] = slot;
                    break;
                }

                case MediaVectorOverlayNode vectorNode:
                {
                    GpuTexture inputTex = stepOutputs[step.InputStepByPort[MediaVectorOverlayNode.VideoInputPort]]!;
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    if (vectorNode.IsBypassed)
                    {
                        _compositeExecutor.Copy(inputTex, slot);
                    }
                    else
                    {
                        vectorDraws += _vectorRenderer.Render(
                            inputTex,
                            slot,
                            vectorNode,
                            timelinePosition,
                            _compositeExecutor);
                    }
                    stepOutputs[index] = slot;
                    break;
                }

                case MediaCompositeNode compositeNode:
                {
                    GpuTexture bgTex = stepOutputs[step.InputStepByPort[MediaCompositeNode.BackgroundInputPort]]!;
                    GpuTexture fgTex = stepOutputs[step.InputStepByPort[MediaCompositeNode.ForegroundInputPort]]!;
                    GpuTexture? maskTex = step.TryGetInputStep(MediaCompositeNode.MaskInputPort, out int maskStep)
                        ? stepOutputs[maskStep]
                        : null;
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    if (compositeNode.IsBypassed)
                    {
                        _compositeExecutor.Copy(bgTex, slot);
                    }
                    else
                    {
                        Vector4 rect = compositeNode.DestinationRectTrack.Evaluate(timelinePosition);
                        float opacity = compositeNode.OpacityTrack.Evaluate(timelinePosition);
                        _compositeExecutor.Composite(
                            bgTex,
                            fgTex,
                            maskTex,
                            slot,
                            rect,
                            opacity,
                            compositeNode.BlendMode);
                        compositePasses++;
                    }
                    stepOutputs[index] = slot;
                    break;
                }

                case MediaBlurNode blurNode:
                {
                    GpuTexture inputTex = stepOutputs[step.InputStepByPort[MediaBlurNode.VideoInputPort]]!;
                    GpuTexture slot = _videoSlotPool[step.VideoOutputSlot];
                    if (blurNode.IsBypassed)
                    {
                        _compositeExecutor.Copy(inputTex, slot);
                    }
                    else
                    {
                        float sigma = blurNode.SigmaTrack.Evaluate(timelinePosition);
                        _compositeExecutor.Blur(inputTex, slot, sigma, blurNode.KernelType);
                        blurPasses++;
                    }
                    stepOutputs[index] = slot;
                    break;
                }

                case MediaTimelineOutputNode:
                {
                    int finalVideoStep = step.InputStepByPort[MediaTimelineOutputNode.VideoInputPort];
                    GpuTexture finalFrame = stepOutputs[finalVideoStep]!;
                    TransferToDestination(finalFrame, destination);
                    break;
                }

                case MediaAudioSourceNode:
                case MediaAudioMixNode:
                    // Audio nodes are evaluated synchronously via RenderAudioBlock
                    break;
            }
        }

        double elapsedMs = (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;
        return new MediaComputeFrameMetrics(
            ExecutedSteps: graph.Steps.Count,
            TransientVideoTextureSlots: _videoSlotPool.Length,
            LutGradePasses: lutPasses,
            OpticalFlowWarpPasses: flowWarps,
            OpticalFlowEstimations: _opticalFlowExecutor.FlowEstimationCount - flowEstBefore,
            OpticalFlowCacheHits: _opticalFlowExecutor.FlowCacheHitCount - flowHitBefore,
            VectorOverlayDraws: vectorDraws,
            CompositePasses: compositePasses,
            BlurPasses: blurPasses,
            ElapsedMilliseconds: elapsedMs);
    }

    /// <summary>
    /// Evaluates the video compute graph directly into a native hardware encoder
    /// surface (<see cref="IMediaGpuEncoderFrame"/>) without CPU pixel readback.
    /// </summary>
    public MediaComputeFrameMetrics RenderToEncoderFrame(
        CompiledMediaComputeGraph graph,
        TimeSpan timelinePosition,
        IMediaGpuEncoderFrame encoderFrame,
        IMediaComputeVideoSourceResolver? sourceResolver = null)
    {
        ArgumentNullException.ThrowIfNull(encoderFrame);
        return RenderFrame(graph, timelinePosition, encoderFrame.Texture, sourceResolver);
    }

    /// <summary>
    /// Evaluates the video compute graph and converts directly on GPU into
    /// planar BT.709 NV12 hardware encoder surfaces (R8 luma + RG8 chroma) with
    /// zero CPU readback.
    /// </summary>
    public MediaComputeFrameMetrics RenderToNv12EncoderPlanes(
        CompiledMediaComputeGraph graph,
        TimeSpan timelinePosition,
        GpuTexture destinationLuma,
        GpuTexture destinationChroma,
        int inFlightSlot,
        IMediaComputeVideoSourceResolver? sourceResolver = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(destinationLuma);
        ArgumentNullException.ThrowIfNull(destinationChroma);
        ObjectDisposedException.ThrowIf(_disposed, this);

        EnsureVideoPool(destinationLuma.Width, destinationLuma.Height, Math.Max(3, graph.RequiredVideoTextureSlots + 1));
        GpuTexture finalRgba = _videoSlotPool[^1];
        MediaComputeFrameMetrics metrics = RenderFrame(graph, timelinePosition, finalRgba, sourceResolver);
        GpuNv12Processor.ProcessRgbaToNv12(finalRgba, destinationLuma, destinationChroma, inFlightSlot);
        return metrics;
    }

    /// <summary>
    /// Evaluates the synchronized audio portion of <paramref name="graph"/> for
    /// one output PCM block at <paramref name="timelinePosition"/>. Supports
    /// optical-flow-synchronized <see cref="RetimingCurve"/> audio resampling
    /// (with cubic Hermite interpolation and overlap-add pitch preservation),
    /// keyframed gain/stereo-balance, fade envelopes, and <see cref="IMediaAudioProcessor"/> chains.
    /// </summary>
    public bool RenderAudioBlock(
        CompiledMediaComputeGraph graph,
        TimeSpan timelinePosition,
        Span<float> destinationInterleaved,
        MediaAudioFormat outputFormat,
        IMediaComputeAudioSourceResolver? audioResolver)
    {
        ArgumentNullException.ThrowIfNull(graph);
        if (timelinePosition < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timelinePosition));
        }

        destinationInterleaved.Clear();
        if (!graph.HasAudioPipeline || audioResolver is null || destinationInterleaved.IsEmpty)
        {
            return false;
        }

        if (!graph.OutputStep.TryGetInputStep(MediaTimelineOutputNode.AudioInputPort, out int audioRootIndex))
        {
            return false;
        }

        int channels = outputFormat.ChannelCount;
        int frameCount = destinationInterleaved.Length / channels;
        if (frameCount <= 0)
        {
            return false;
        }

        int sampleCount = checked(frameCount * channels);
        EvaluateAudioStep(
            graph,
            audioRootIndex,
            timelinePosition,
            destinationInterleaved[..sampleCount],
            frameCount,
            outputFormat,
            audioResolver);
        return true;
    }

    private void EvaluateAudioStep(
        CompiledMediaComputeGraph graph,
        int stepIndex,
        TimeSpan timelinePosition,
        Span<float> outputBuffer,
        int frameCount,
        MediaAudioFormat outputFormat,
        IMediaComputeAudioSourceResolver audioResolver)
    {
        CompiledMediaComputeStep step = graph.Steps[stepIndex];
        outputBuffer.Clear();

        switch (step.Node)
        {
            case MediaAudioSourceNode sourceNode:
            {
                if (sourceNode.IsBypassed ||
                    !audioResolver.TryResolveAudioSource(
                        sourceNode,
                        out ReadOnlyMemory<float> srcMemory,
                        out MediaAudioFormat srcFormat) ||
                    srcMemory.IsEmpty)
                {
                    return;
                }

                ReadOnlySpan<float> src = srcMemory.Span;
                int srcChannels = srcFormat.ChannelCount;
                int srcTotalFrames = src.Length / srcChannels;
                if (srcTotalFrames <= 0)
                {
                    return;
                }

                int outChannels = outputFormat.ChannelCount;
                double outRate = outputFormat.SampleRate;
                double srcRate = srcFormat.SampleRate;
                double clipStartSec = sourceNode.Delay.TotalSeconds;
                double clipEndSec = sourceNode.Duration == TimeSpan.MaxValue
                    ? double.PositiveInfinity
                    : clipStartSec + sourceNode.Duration.TotalSeconds;
                double trimSec = sourceNode.TrimStart.TotalSeconds;
                TimeSpan sourceDurationLimit = TimeSpan.FromSeconds(srcTotalFrames / srcRate);

                for (int f = 0; f < frameCount; f++)
                {
                    double outSec = timelinePosition.TotalSeconds + f / outRate;
                    if (outSec < clipStartSec || outSec >= clipEndSec)
                    {
                        continue;
                    }

                    TimeSpan localTime = TimeSpan.FromSeconds(outSec - clipStartSec);
                    double srcSec;
                    if (sourceNode.RetimingCurve is { } curve)
                    {
                        TimeSpan retimed = curve.EvaluateSourceTime(localTime, sourceDurationLimit);
                        srcSec = trimSec + retimed.TotalSeconds;
                    }
                    else
                    {
                        srcSec = trimSec + localTime.TotalSeconds;
                    }

                    double srcFramePos = srcSec * srcRate;
                    if (srcFramePos < 0d || srcFramePos >= srcTotalFrames - 1)
                    {
                        continue;
                    }

                    float gain = Math.Max(0f, sourceNode.GainTrack.Evaluate(localTime));
                    float balance = Math.Clamp(sourceNode.BalanceTrack.Evaluate(localTime), -1f, 1f);
                    MediaAudioStereoLevels levels = MediaAudioStereoLevels.FromBalance(balance).Scale(gain);

                    for (int ch = 0; ch < outChannels; ch++)
                    {
                        int srcCh = Math.Min(ch, srcChannels - 1);
                        float sample = SampleCubicHermite(src, srcChannels, srcTotalFrames, srcFramePos, srcCh);
                        float level = outChannels == 2
                            ? (ch == 0 ? levels.Left : levels.Right)
                            : gain;
                        outputBuffer[f * outChannels + ch] = sample * level;
                    }
                }
                break;
            }

            case MediaAudioMixNode mixNode:
            {
                if (_audioMixScratch.Length < outputBuffer.Length)
                {
                    _audioMixScratch = new float[outputBuffer.Length];
                }

                // Sum all connected audio channels into outputBuffer
                for (int chIdx = 0; chIdx < MediaAudioMixNode.MaxInputChannels; chIdx++)
                {
                    string portName = MediaAudioMixNode.InputPortName(chIdx);
                    if (!step.TryGetInputStep(portName, out int childStepIndex))
                    {
                        continue;
                    }

                    Span<float> scratch = _audioMixScratch.AsSpan(0, outputBuffer.Length);
                    EvaluateAudioStep(
                        graph,
                        childStepIndex,
                        timelinePosition,
                        scratch,
                        frameCount,
                        outputFormat,
                        audioResolver);
                    for (int i = 0; i < outputBuffer.Length; i++)
                    {
                        outputBuffer[i] += scratch[i];
                    }
                }

                if (mixNode.IsBypassed)
                {
                    return;
                }

                // Apply keyframed master gain, stereo balance, and fade-in/fade-out envelopes
                int outChannels = outputFormat.ChannelCount;
                double outRate = outputFormat.SampleRate;
                double fadeInSec = Math.Max(0d, mixNode.FadeInDuration.TotalSeconds);
                double fadeOutSec = Math.Max(0d, mixNode.FadeOutDuration.TotalSeconds);
                double totalSec = Math.Max(0d, mixNode.TotalDuration.TotalSeconds);

                for (int f = 0; f < frameCount; f++)
                {
                    double tSec = timelinePosition.TotalSeconds + f / outRate;
                    TimeSpan t = TimeSpan.FromSeconds(tSec);
                    float env = 1f;
                    if (fadeInSec > 0d && tSec < fadeInSec)
                    {
                        env *= (float)Math.Clamp(tSec / fadeInSec, 0d, 1d);
                    }
                    if (fadeOutSec > 0d && totalSec > 0d && tSec > totalSec - fadeOutSec)
                    {
                        env *= (float)Math.Clamp((totalSec - tSec) / fadeOutSec, 0d, 1d);
                    }

                    float masterGain = Math.Max(0f, mixNode.MasterGainTrack.Evaluate(t)) * env;
                    float masterBalance = Math.Clamp(mixNode.MasterBalanceTrack.Evaluate(t), -1f, 1f);
                    MediaAudioStereoLevels levels = MediaAudioStereoLevels.FromBalance(masterBalance).Scale(masterGain);

                    for (int ch = 0; ch < outChannels; ch++)
                    {
                        int idx = f * outChannels + ch;
                        float level = outChannels == 2
                            ? (ch == 0 ? levels.Left : levels.Right)
                            : masterGain;
                        outputBuffer[idx] *= level;
                    }
                }

                // Execute attached IMediaAudioProcessor chain in declaration order
                if (mixNode.Processors.Count > 0)
                {
                    var context = new MediaAudioProcessContext(outputFormat, frameCount, timelinePosition);
                    for (int p = 0; p < mixNode.Processors.Count; p++)
                    {
                        mixNode.Processors[p].Process(outputBuffer, in context);
                    }
                }

                // Final safety clamp against non-finite values
                for (int i = 0; i < outputBuffer.Length; i++)
                {
                    float v = outputBuffer[i];
                    outputBuffer[i] = float.IsFinite(v) ? Math.Clamp(v, -1f, 1f) : 0f;
                }
                break;
            }
        }
    }

    private static float SampleCubicHermite(
        ReadOnlySpan<float> interleaved,
        int channels,
        int totalFrames,
        double framePosition,
        int channel)
    {
        int i1 = Math.Clamp((int)Math.Floor(framePosition), 0, totalFrames - 1);
        int i0 = Math.Max(0, i1 - 1);
        int i2 = Math.Min(totalFrames - 1, i1 + 1);
        int i3 = Math.Min(totalFrames - 1, i1 + 2);
        float t = (float)(framePosition - i1);

        float y0 = interleaved[i0 * channels + channel];
        float y1 = interleaved[i1 * channels + channel];
        float y2 = interleaved[i2 * channels + channel];
        float y3 = interleaved[i3 * channels + channel];

        float c0 = y1;
        float c1 = 0.5f * (y2 - y0);
        float c2 = y0 - 2.5f * y1 + 2f * y2 - 0.5f * y3;
        float c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);
        return ((c3 * t + c2) * t + c1) * t + c0;
    }

    private void RenderVideoSourceAtTime(
        MediaVideoSourceNode sourceNode,
        TimeSpan timelinePosition,
        GpuTexture targetSlot,
        IMediaComputeVideoSourceResolver? resolver)
    {
        TimeSpan localTime = timelinePosition >= sourceNode.StartTime
            ? timelinePosition - sourceNode.StartTime
            : TimeSpan.Zero;
        if (localTime > sourceNode.Duration)
        {
            localTime = sourceNode.Duration;
        }
        TimeSpan sourceTime = sourceNode.TrimStart + localTime;
        double fps = (double)sourceNode.SourceFrameRateNumerator / sourceNode.SourceFrameRateDenominator;
        long frameIndex = Math.Max(0L, (long)Math.Floor(sourceTime.TotalSeconds * fps));

        if (!sourceNode.IsBypassed &&
            resolver is not null &&
            resolver.TryResolveVideoFrame(
                sourceNode,
                sourceTime,
                frameIndex,
                _context,
                targetSlot.Width,
                targetSlot.Height,
                out GpuTexture? resolved) &&
            resolved is not null)
        {
            _compositeExecutor.Copy(resolved, targetSlot);
            return;
        }

        if (sourceNode.SolidArgbColor is uint argb)
        {
            _compositeExecutor.FillSolidColor(targetSlot, argb);
            return;
        }

        _compositeExecutor.FillSolidColor(targetSlot, Vector4.Zero);
    }

    private GpuTexture ResolveBracketingFrame(
        CompiledMediaComputeGraph graph,
        CompiledMediaComputeStep upstreamStep,
        TimeSpan sampleTime,
        long frameIndex,
        int slotIndex,
        IMediaComputeVideoSourceResolver? resolver)
    {
        EnsureRetimeScratch(_poolWidth, _poolHeight);
        GpuTexture target = slotIndex == 0 ? _retimeScratchA! : _retimeScratchB!;
        var cacheKey = (upstreamStep.Node.Id, frameIndex);

        if (slotIndex == 0 && _retimeCacheKeyA == cacheKey)
        {
            return target;
        }
        if (slotIndex == 1 && _retimeCacheKeyB == cacheKey)
        {
            return target;
        }

        // Check if the other scratch already holds the needed frame (common during monotonic playback!)
        if (slotIndex == 0 && _retimeCacheKeyB == cacheKey)
        {
            (_retimeScratchA, _retimeScratchB) = (_retimeScratchB, _retimeScratchA);
            (_retimeCacheKeyA, _retimeCacheKeyB) = (_retimeCacheKeyB, _retimeCacheKeyA);
            return _retimeScratchA!;
        }
        if (slotIndex == 1 && _retimeCacheKeyA == cacheKey)
        {
            (_retimeScratchA, _retimeScratchB) = (_retimeScratchB, _retimeScratchA);
            (_retimeCacheKeyA, _retimeCacheKeyB) = (_retimeCacheKeyB, _retimeCacheKeyA);
            return _retimeScratchB!;
        }

        GpuTexture rendered = EvaluateUpstreamAtTime(graph, upstreamStep, sampleTime, target, resolver);
        if (!ReferenceEquals(rendered, target))
        {
            _compositeExecutor.Copy(rendered, target);
        }

        if (slotIndex == 0)
        {
            _retimeCacheKeyA = cacheKey;
        }
        else
        {
            _retimeCacheKeyB = cacheKey;
        }
        return target;
    }

    private GpuTexture EvaluateUpstreamAtTime(
        CompiledMediaComputeGraph graph,
        CompiledMediaComputeStep upstreamStep,
        TimeSpan sampleTime,
        GpuTexture target,
        IMediaComputeVideoSourceResolver? resolver)
    {
        if (upstreamStep.Node is MediaVideoSourceNode sourceNode)
        {
            double fps = (double)sourceNode.SourceFrameRateNumerator / sourceNode.SourceFrameRateDenominator;
            long frameIdx = Math.Max(0L, (long)Math.Floor(sampleTime.TotalSeconds * fps));
            if (!sourceNode.IsBypassed &&
                resolver is not null &&
                resolver.TryResolveVideoFrame(
                    sourceNode,
                    sourceNode.TrimStart + sampleTime,
                    frameIdx,
                    _context,
                    target.Width,
                    target.Height,
                    out GpuTexture? resolved) &&
                resolved is not null)
            {
                _compositeExecutor.Copy(resolved, target);
                return target;
            }

            if (sourceNode.SolidArgbColor is uint argb)
            {
                _compositeExecutor.FillSolidColor(target, argb);
                return target;
            }

            _compositeExecutor.FillSolidColor(target, Vector4.Zero);
            return target;
        }

        // General fallback: evaluate a single-pass upstream node chain into target
        if (upstreamStep.Node is MediaColorGradeNode gradeNode &&
            upstreamStep.TryGetInputStep(MediaColorGradeNode.VideoInputPort, out int gradeInIdx))
        {
            GpuTexture temp = _videoSlotPool[upstreamStep.VideoOutputSlot];
            EvaluateUpstreamAtTime(graph, graph.Steps[gradeInIdx], sampleTime, temp, resolver);
            _lutExecutor.Execute(temp, target, gradeNode, sampleTime);
            return target;
        }

        if (upstreamStep.Node is MediaBlurNode blurNode &&
            upstreamStep.TryGetInputStep(MediaBlurNode.VideoInputPort, out int blurInIdx))
        {
            GpuTexture temp = _videoSlotPool[upstreamStep.VideoOutputSlot];
            EvaluateUpstreamAtTime(graph, graph.Steps[blurInIdx], sampleTime, temp, resolver);
            _compositeExecutor.Blur(temp, target, blurNode.SigmaTrack.Evaluate(sampleTime), blurNode.KernelType);
            return target;
        }

        _compositeExecutor.FillSolidColor(target, Vector4.Zero);
        return target;
    }

    private void TransferToDestination(GpuTexture finalFrame, GpuTexture destination)
    {
        if (ReferenceEquals(finalFrame, destination))
        {
            return;
        }
        if (destination.Format == TextureFormat.Rgba8Unorm &&
            destination.Usage.HasFlag(TextureUsage.StorageBinding))
        {
            _compositeExecutor.Copy(finalFrame, destination);
            return;
        }
        if (destination.Format == finalFrame.Format &&
            destination.Width == finalFrame.Width &&
            destination.Height == finalFrame.Height &&
            destination.Usage.HasFlag(TextureUsage.CopyDst) &&
            finalFrame.Usage.HasFlag(TextureUsage.CopySrc))
        {
            destination.CopyFrom(finalFrame);
            return;
        }
        if (destination.Usage.HasFlag(TextureUsage.RenderAttachment))
        {
            GpuTextureBlitter.Blit(finalFrame, destination.ViewPtr, destination.Format);
            return;
        }

        throw new InvalidOperationException(
            $"Destination texture ({destination.Format}, {destination.Usage}) requires StorageBinding, CopyDst, or RenderAttachment usage.");
    }

    private static (uint FpsNum, uint FpsDen, TimeSpan? DurationLimit) ResolveUpstreamTiming(
        CompiledMediaComputeGraph graph,
        CompiledMediaComputeStep step)
    {
        CompiledMediaComputeStep current = step;
        for (int guard = 0; guard < graph.Steps.Count; guard++)
        {
            if (current.Node is MediaVideoSourceNode src)
            {
                return (src.SourceFrameRateNumerator, src.SourceFrameRateDenominator, src.Duration);
            }
            if (current.InputStepByPort.Count == 0)
            {
                break;
            }
            int nextIndex = -1;
            foreach (int candidate in current.InputStepByPort.Values)
            {
                nextIndex = candidate;
                break;
            }
            if (nextIndex < 0)
            {
                break;
            }
            current = graph.Steps[nextIndex];
        }

        MediaTimelineOutputNode output = graph.OutputNode;
        return (output.FrameRateNumerator, output.FrameRateDenominator, output.Duration > TimeSpan.Zero ? output.Duration : null);
    }

    private static TimeSpan FrameIndexToTime(long frameIndex, uint fpsNum, uint fpsDen)
    {
        if (frameIndex <= 0)
        {
            return TimeSpan.Zero;
        }
        double seconds = frameIndex * ((double)fpsDen / fpsNum);
        return TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
    }

    private static bool[] ComputeDeferredOpticalFlowSources(CompiledMediaComputeGraph graph)
    {
        int count = graph.Steps.Count;
        var deferred = new bool[count];
        var totalConsumers = new int[count];
        var flowConsumers = new int[count];

        for (int i = 0; i < count; i++)
        {
            CompiledMediaComputeStep step = graph.Steps[i];
            foreach (int srcIdx in step.InputStepByPort.Values)
            {
                totalConsumers[srcIdx]++;
                if (step.Node is MediaOpticalFlowRetimeNode)
                {
                    flowConsumers[srcIdx]++;
                }
            }
        }

        for (int i = 0; i < count; i++)
        {
            if (totalConsumers[i] > 0 &&
                totalConsumers[i] == flowConsumers[i] &&
                graph.Steps[i].Node is MediaVideoSourceNode)
            {
                deferred[i] = true;
            }
        }
        return deferred;
    }

    private void EnsureVideoPool(uint width, uint height, int slotCount)
    {
        if (_poolWidth == width &&
            _poolHeight == height &&
            _videoSlotPool.Length >= slotCount)
        {
            return;
        }

        ReleaseVideoPool();
        _videoSlotPool = new GpuTexture[slotCount];
        for (int i = 0; i < slotCount; i++)
        {
            _videoSlotPool[i] = new GpuTexture(
                _context,
                width,
                height,
                TextureFormat.Rgba8Unorm,
                TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc | TextureUsage.CopyDst,
                $"MediaComputeTimeline VideoSlot {i}");
        }
        _poolWidth = width;
        _poolHeight = height;
    }

    private void EnsureRetimeScratch(uint width, uint height)
    {
        if (_retimeScratchA is not null &&
            !_retimeScratchA.IsDisposed &&
            _retimeScratchA.Width == width &&
            _retimeScratchA.Height == height)
        {
            return;
        }

        _retimeScratchA?.Dispose();
        _retimeScratchB?.Dispose();
        _retimeScratchA = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc | TextureUsage.CopyDst,
            "MediaComputeTimeline RetimeFrameA");
        _retimeScratchB = new GpuTexture(
            _context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.StorageBinding | TextureUsage.CopySrc | TextureUsage.CopyDst,
            "MediaComputeTimeline RetimeFrameB");
        _retimeCacheKeyA = null;
        _retimeCacheKeyB = null;
    }

    private void ReleaseVideoPool()
    {
        for (int i = 0; i < _videoSlotPool.Length; i++)
        {
            _videoSlotPool[i]?.Dispose();
        }
        _videoSlotPool = [];
        _retimeScratchA?.Dispose();
        _retimeScratchB?.Dispose();
        _retimeScratchA = null;
        _retimeScratchB = null;
        _retimeCacheKeyA = null;
        _retimeCacheKeyB = null;
        _poolWidth = 0;
        _poolHeight = 0;
    }

    public void InvalidateCaches()
    {
        _retimeCacheKeyA = null;
        _retimeCacheKeyB = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        ReleaseVideoPool();
        _lutExecutor.Dispose();
        _opticalFlowExecutor.Dispose();
        _vectorRenderer.Dispose();
        _compositeExecutor.Dispose();
    }
}
