using System.Collections.ObjectModel;
using System.Numerics;
using ProGPU.Media.Audio;
using ProGPU.Media.Effects;

namespace ProGPU.Media.Editing;

public enum MediaComputePortKind
{
    VideoFrame = 0,
    OpticalFlowField = 1,
    AudioBuffer = 2
}

public enum MediaComputePortDirection
{
    Input = 0,
    Output = 1
}

public readonly record struct MediaComputePort(
    string Name,
    MediaComputePortKind Kind,
    MediaComputePortDirection Direction,
    bool IsRequired = true);

public readonly record struct MediaComputeConnection(
    string SourceNodeId,
    string SourcePort,
    string TargetNodeId,
    string TargetPort);

/// <summary>
/// Selects how <see cref="MediaOpticalFlowRetimeNode"/> synthesizes fractional
/// intermediate frames between decoded source samples.
/// </summary>
public enum OpticalFlowRetimeMode
{
    NearestFrame = 0,
    FrameBlend = 1,
    OpticalFlowLinear = 2,
    OpticalFlowBidirectional = 3,
    VisualizeFlow = 4
}

/// <summary>
/// Controls multi-scale GPU optical-flow estimation quality and smoothing.
/// </summary>
public readonly record struct OpticalFlowQualitySettings(
    int PyramidLevels = 3,
    int SearchRadius = 3,
    int PatchRadius = 1,
    float GradientWeight = 0.5f,
    float RegularizationWeight = 0.002f,
    float MaxDisplacementPixels = 32f,
    int SmoothingRadius = 2,
    float SpatialSigma = 1.5f,
    float RangeSigma = 0.08f,
    float FlowSigma = 2.0f,
    float OcclusionThreshold = 1.5f,
    float FlowScale = 1.0f)
{
    public OpticalFlowQualitySettings()
        : this(PyramidLevels: 3)
    {
    }

    public static OpticalFlowQualitySettings Balanced => new(PyramidLevels: 3);

    public static OpticalFlowQualitySettings Fast => new(
        PyramidLevels: 2,
        SearchRadius: 2,
        PatchRadius: 1,
        SmoothingRadius: 1);

    public static OpticalFlowQualitySettings HighQuality => new(
        PyramidLevels: 4,
        SearchRadius: 4,
        PatchRadius: 2,
        SmoothingRadius: 3,
        MaxDisplacementPixels: 64f);

    public void Validate()
    {
        if (PyramidLevels is < 1 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(PyramidLevels));
        }
        if (SearchRadius is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(SearchRadius));
        }
        if (PatchRadius is < 1 or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(PatchRadius));
        }
        if (!float.IsFinite(GradientWeight) || GradientWeight < 0f ||
            !float.IsFinite(RegularizationWeight) || RegularizationWeight < 0f ||
            !float.IsFinite(MaxDisplacementPixels) || MaxDisplacementPixels <= 0f ||
            SmoothingRadius is < 0 or > 3 ||
            !float.IsFinite(SpatialSigma) || SpatialSigma <= 0f ||
            !float.IsFinite(RangeSigma) || RangeSigma <= 0f ||
            !float.IsFinite(FlowSigma) || FlowSigma <= 0f ||
            !float.IsFinite(OcclusionThreshold) || OcclusionThreshold <= 0f ||
            !float.IsFinite(FlowScale) || FlowScale < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(OpticalFlowQualitySettings));
        }
    }
}

public enum MediaBlurKernelType
{
    Gaussian = 0,
    Box = 1
}

/// <summary>
/// Base class for all typed audio and video nodes inside a <see cref="MediaComputeGraph"/>.
/// </summary>
public abstract class MediaComputeNode
{
    protected MediaComputeNode(string id, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = id;
        Name = string.IsNullOrWhiteSpace(name) ? id : name;
    }

    public string Id { get; }

    public string Name { get; set; }

    public bool IsBypassed { get; set; }

    public abstract IReadOnlyList<MediaComputePort> Ports { get; }

    public bool TryGetPort(
        string portName,
        MediaComputePortDirection direction,
        out MediaComputePort port)
    {
        IReadOnlyList<MediaComputePort> ports = Ports;
        for (int index = 0; index < ports.Count; index++)
        {
            if (ports[index].Direction == direction &&
                string.Equals(ports[index].Name, portName, StringComparison.Ordinal))
            {
                port = ports[index];
                return true;
            }
        }
        port = default;
        return false;
    }

    public virtual void Validate()
    {
    }

    public abstract MediaComputeNode Clone();
}

/// <summary>
/// Controls what <see cref="MediaVideoSourceNode"/> emits when evaluated outside
/// its active timeline window <c>[StartTime, StartTime + Duration)</c>.
/// </summary>
public enum MediaVideoOutOfRangeBehavior
{
    HoldEdgeFrame = 0,
    Transparent = 1
}

/// <summary>
/// Timeline video source node producing GPU video frames from a solid color,
/// a media URI/clip identifier, or a caller-provided GPU frame source resolver.
/// </summary>
public sealed class MediaVideoSourceNode : MediaComputeNode
{
    public const string VideoOutputPort = "video";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output)
        ]);

    private TimeSpan _startTime;
    private TimeSpan _duration = TimeSpan.FromSeconds(5);
    private TimeSpan _trimStart;
    private uint _frameRateNumerator = 30;
    private uint _frameRateDenominator = 1;

    public MediaVideoSourceNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public string? SourceKey { get; set; }

    public Uri? SourceUri { get; set; }

    /// <summary>
    /// Optional packed ARGB solid color (0xAARRGGBB) generated directly on the GPU
    /// when no decoded texture source is bound.
    /// </summary>
    public uint? SolidArgbColor { get; set; }

    public MediaVideoOutOfRangeBehavior OutOfRangeBehavior { get; set; } =
        MediaVideoOutOfRangeBehavior.HoldEdgeFrame;

    public TimeSpan StartTime
    {
        get => _startTime;
        set
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _startTime = value;
        }
    }

    public TimeSpan Duration
    {
        get => _duration;
        set
        {
            if (value <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _duration = value;
        }
    }

    public TimeSpan TrimStart
    {
        get => _trimStart;
        set
        {
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _trimStart = value;
        }
    }

    public uint SourceFrameRateNumerator
    {
        get => _frameRateNumerator;
        set
        {
            ArgumentOutOfRangeException.ThrowIfZero(value);
            _frameRateNumerator = value;
        }
    }

    public uint SourceFrameRateDenominator
    {
        get => _frameRateDenominator;
        set
        {
            ArgumentOutOfRangeException.ThrowIfZero(value);
            _frameRateDenominator = value;
        }
    }

    public override void Validate()
    {
        if (!Enum.IsDefined(OutOfRangeBehavior))
        {
            throw new ArgumentOutOfRangeException(nameof(OutOfRangeBehavior));
        }
    }

    public override MediaComputeNode Clone() =>
        new MediaVideoSourceNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            SourceKey = SourceKey,
            SourceUri = SourceUri,
            SolidArgbColor = SolidArgbColor,
            OutOfRangeBehavior = OutOfRangeBehavior,
            StartTime = StartTime,
            Duration = Duration,
            TrimStart = TrimStart,
            SourceFrameRateNumerator = SourceFrameRateNumerator,
            SourceFrameRateDenominator = SourceFrameRateDenominator
        };
}

/// <summary>
/// Real-time GPU color grading node combining keyframed primary wheels
/// (exposure, white balance, lift/gamma/gain, brightness/contrast/saturation/grayscale/sepia/invert)
/// with 3D LUT trilinear or tetrahedral grading.
/// </summary>
public sealed class MediaColorGradeNode : MediaComputeNode
{
    public const string VideoInputPort = "video";
    public const string VideoOutputPort = "video";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output)
        ]);

    public MediaColorGradeNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public ColorLut3D? Lut { get; set; }

    public ColorLutInterpolationMode InterpolationMode { get; set; } =
        ColorLutInterpolationMode.Tetrahedral;

    public ColorLutColorSpaceMode ColorSpaceMode { get; set; } =
        ColorLutColorSpaceMode.Direct;

    public KeyframeTrack<float> LutIntensityTrack { get; } = new(1f);

    /// <summary>Exposure adjustment in photographic stops (e.g. -2 to +2).</summary>
    public KeyframeTrack<float> ExposureStopsTrack { get; } = new(0f);

    /// <summary>White-balance temperature shift in [-1, 1] (cool to warm).</summary>
    public KeyframeTrack<float> TemperatureTrack { get; } = new(0f);

    /// <summary>White-balance tint shift in [-1, 1] (green to magenta).</summary>
    public KeyframeTrack<float> TintTrack { get; } = new(0f);

    /// <summary>Primary lift offset per RGB channel.</summary>
    public KeyframeTrack<Vector3> LiftTrack { get; } = new(Vector3.Zero);

    /// <summary>Primary gamma exponent per RGB channel (default 1,1,1).</summary>
    public KeyframeTrack<Vector3> GammaTrack { get; } = new(Vector3.One);

    /// <summary>Primary gain multiplier per RGB channel (default 1,1,1).</summary>
    public KeyframeTrack<Vector3> GainTrack { get; } = new(Vector3.One);

    public KeyframeTrack<float> BrightnessTrack { get; } = new(0f);

    public KeyframeTrack<float> ContrastTrack { get; } = new(1f);

    public KeyframeTrack<float> SaturationTrack { get; } = new(1f);

    public KeyframeTrack<float> GrayscaleTrack { get; } = new(0f);

    public KeyframeTrack<float> SepiaTrack { get; } = new(0f);

    public KeyframeTrack<float> InvertTrack { get; } = new(0f);

    public override void Validate()
    {
        if (!Enum.IsDefined(InterpolationMode))
        {
            throw new ArgumentOutOfRangeException(nameof(InterpolationMode));
        }
        if (!Enum.IsDefined(ColorSpaceMode))
        {
            throw new ArgumentOutOfRangeException(nameof(ColorSpaceMode));
        }
    }

    public MediaVideoColorTransform EvaluateAffineTransform(TimeSpan time) =>
        MediaVideoColorEffectFactory.CreateTransform(
            brightness: Math.Clamp(BrightnessTrack.Evaluate(time), -1f, 1f),
            contrast: Math.Clamp(ContrastTrack.Evaluate(time), 0f, 2f),
            saturation: Math.Clamp(SaturationTrack.Evaluate(time), 0f, 2f),
            grayscale: Math.Clamp(GrayscaleTrack.Evaluate(time), 0f, 1f),
            sepia: Math.Clamp(SepiaTrack.Evaluate(time), 0f, 1f),
            invert: Math.Clamp(InvertTrack.Evaluate(time), 0f, 1f));

    public override MediaComputeNode Clone()
    {
        var clone = new MediaColorGradeNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            Lut = Lut,
            InterpolationMode = InterpolationMode,
            ColorSpaceMode = ColorSpaceMode
        };
        CopyTrack(LutIntensityTrack, clone.LutIntensityTrack);
        CopyTrack(ExposureStopsTrack, clone.ExposureStopsTrack);
        CopyTrack(TemperatureTrack, clone.TemperatureTrack);
        CopyTrack(TintTrack, clone.TintTrack);
        CopyTrack(LiftTrack, clone.LiftTrack);
        CopyTrack(GammaTrack, clone.GammaTrack);
        CopyTrack(GainTrack, clone.GainTrack);
        CopyTrack(BrightnessTrack, clone.BrightnessTrack);
        CopyTrack(ContrastTrack, clone.ContrastTrack);
        CopyTrack(SaturationTrack, clone.SaturationTrack);
        CopyTrack(GrayscaleTrack, clone.GrayscaleTrack);
        CopyTrack(SepiaTrack, clone.SepiaTrack);
        CopyTrack(InvertTrack, clone.InvertTrack);
        return clone;
    }

    private static void CopyTrack<T>(KeyframeTrack<T> src, KeyframeTrack<T> dst)
        where T : struct
    {
        dst.DefaultValue = src.DefaultValue;
        dst.Clear();
        for (int index = 0; index < src.Count; index++)
        {
            dst.SetKeyframe(src.Keyframes[index]);
        }
    }
}

/// <summary>
/// GPU optical-flow retiming node estimating bidirectional motion vectors and
/// synthesizing occlusion-aware intermediate frames along a <see cref="RetimingCurve"/>.
/// </summary>
public sealed class MediaOpticalFlowRetimeNode : MediaComputeNode
{
    public const string VideoInputPort = "video";
    public const string VideoOutputPort = "video";
    public const string FlowOutputPort = "flow";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output),
            new MediaComputePort(FlowOutputPort, MediaComputePortKind.OpticalFlowField, MediaComputePortDirection.Output, IsRequired: false)
        ]);

    private RetimingCurve _retimingCurve;

    public MediaOpticalFlowRetimeNode(
        string id,
        RetimingCurve? retimingCurve = null,
        string? name = null)
        : base(id, name)
    {
        _retimingCurve = retimingCurve ?? new RetimingCurve(1d);
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public RetimingCurve RetimingCurve
    {
        get => _retimingCurve;
        set => _retimingCurve = value ?? throw new ArgumentNullException(nameof(value));
    }

    public OpticalFlowRetimeMode Mode { get; set; } =
        OpticalFlowRetimeMode.OpticalFlowBidirectional;

    public OpticalFlowQualitySettings Quality { get; set; } =
        OpticalFlowQualitySettings.Balanced;

    public override void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(Mode));
        }
        Quality.Validate();
    }

    public override MediaComputeNode Clone() =>
        new MediaOpticalFlowRetimeNode(Id, _retimingCurve.Clone(), Name)
        {
            IsBypassed = IsBypassed,
            Mode = Mode,
            Quality = Quality
        };
}

/// <summary>
/// GPU compute node that renders keyframed <see cref="KeyframedVectorOverlayElement"/>s
/// using the shared <see cref="ProGPU.Vector.PathAtlas"/> and composites them onto the
/// incoming video frame with full brush and blend-mode support.
/// </summary>
public sealed class MediaVectorOverlayNode : MediaComputeNode
{
    public const string VideoInputPort = "video";
    public const string VideoOutputPort = "video";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output)
        ]);

    private readonly List<KeyframedVectorOverlayElement> _elements = [];

    public MediaVectorOverlayNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public IList<KeyframedVectorOverlayElement> Elements => _elements;

    public override void Validate()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < _elements.Count; index++)
        {
            KeyframedVectorOverlayElement element = _elements[index]
                ?? throw new InvalidOperationException(
                    $"Vector overlay node '{Id}' contains a null element at index {index}.");
            if (!ids.Add(element.Id))
            {
                throw new InvalidOperationException(
                    $"Vector overlay node '{Id}' contains duplicate element ID '{element.Id}'.");
            }
        }
    }

    public override MediaComputeNode Clone()
    {
        var clone = new MediaVectorOverlayNode(Id, Name)
        {
            IsBypassed = IsBypassed
        };
        for (int index = 0; index < _elements.Count; index++)
        {
            clone._elements.Add(_elements[index].Clone());
        }
        return clone;
    }
}

/// <summary>
/// Multi-layer GPU compute compositing node combining a background frame,
/// foreground frame, and optional alpha mask inside a keyframed normalized rect.
/// </summary>
public sealed class MediaCompositeNode : MediaComputeNode
{
    public const string BackgroundInputPort = "background";
    public const string ForegroundInputPort = "foreground";
    public const string MaskInputPort = "mask";
    public const string VideoOutputPort = "video";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(BackgroundInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(ForegroundInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(MaskInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input, IsRequired: false),
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output)
        ]);

    public MediaCompositeNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public MediaComputeBlendMode BlendMode { get; set; } = MediaComputeBlendMode.SrcOver;

    /// <summary>Keyframed normalized destination rectangle (X, Y, Width, Height).</summary>
    public KeyframeTrack<Vector4> DestinationRectTrack { get; } =
        new(new Vector4(0f, 0f, 1f, 1f));

    public KeyframeTrack<float> OpacityTrack { get; } = new(1f);

    public override void Validate()
    {
        if (!Enum.IsDefined(BlendMode))
        {
            throw new ArgumentOutOfRangeException(nameof(BlendMode));
        }
    }

    public override MediaComputeNode Clone()
    {
        var clone = new MediaCompositeNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            BlendMode = BlendMode
        };
        clone.DestinationRectTrack.DefaultValue = DestinationRectTrack.DefaultValue;
        for (int i = 0; i < DestinationRectTrack.Count; i++)
        {
            clone.DestinationRectTrack.SetKeyframe(DestinationRectTrack.Keyframes[i]);
        }
        clone.OpacityTrack.DefaultValue = OpacityTrack.DefaultValue;
        for (int i = 0; i < OpacityTrack.Count; i++)
        {
            clone.OpacityTrack.SetKeyframe(OpacityTrack.Keyframes[i]);
        }
        return clone;
    }
}

/// <summary>
/// Separable GPU Gaussian or Box blur node with keyframed radius/sigma.
/// </summary>
public sealed class MediaBlurNode : MediaComputeNode
{
    public const string VideoInputPort = "video";
    public const string VideoOutputPort = "video";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input),
            new MediaComputePort(VideoOutputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Output)
        ]);

    public MediaBlurNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public MediaBlurKernelType KernelType { get; set; } = MediaBlurKernelType.Gaussian;

    public KeyframeTrack<float> SigmaTrack { get; } = new(0f);

    public override void Validate()
    {
        if (!Enum.IsDefined(KernelType))
        {
            throw new ArgumentOutOfRangeException(nameof(KernelType));
        }
    }

    public override MediaComputeNode Clone()
    {
        var clone = new MediaBlurNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            KernelType = KernelType
        };
        clone.SigmaTrack.DefaultValue = SigmaTrack.DefaultValue;
        for (int i = 0; i < SigmaTrack.Count; i++)
        {
            clone.SigmaTrack.SetKeyframe(SigmaTrack.Keyframes[i]);
        }
        return clone;
    }
}

/// <summary>
/// Timeline audio source node with keyframed gain/balance and optional synchronized
/// <see cref="RetimingCurve"/> for audio-video retiming lock.
/// </summary>
public sealed class MediaAudioSourceNode : MediaComputeNode
{
    public const string AudioOutputPort = "audio";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(AudioOutputPort, MediaComputePortKind.AudioBuffer, MediaComputePortDirection.Output)
        ]);

    public MediaAudioSourceNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public string? SourceKey { get; set; }

    public Uri? SourceUri { get; set; }

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public TimeSpan TrimStart { get; set; } = TimeSpan.Zero;

    public TimeSpan Duration { get; set; } = TimeSpan.MaxValue;

    public RetimingCurve? RetimingCurve { get; set; }

    public bool PreservePitch { get; set; } = true;

    public KeyframeTrack<float> GainTrack { get; } = new(1f);

    public KeyframeTrack<float> BalanceTrack { get; } = new(0f);

    public override MediaComputeNode Clone()
    {
        var clone = new MediaAudioSourceNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            SourceKey = SourceKey,
            SourceUri = SourceUri,
            Delay = Delay,
            TrimStart = TrimStart,
            Duration = Duration,
            RetimingCurve = RetimingCurve?.Clone(),
            PreservePitch = PreservePitch
        };
        clone.GainTrack.DefaultValue = GainTrack.DefaultValue;
        for (int i = 0; i < GainTrack.Count; i++)
        {
            clone.GainTrack.SetKeyframe(GainTrack.Keyframes[i]);
        }
        clone.BalanceTrack.DefaultValue = BalanceTrack.DefaultValue;
        for (int i = 0; i < BalanceTrack.Count; i++)
        {
            clone.BalanceTrack.SetKeyframe(BalanceTrack.Keyframes[i]);
        }
        return clone;
    }
}

/// <summary>
/// Multi-input audio mixing node combining up to 8 audio tracks with keyframed
/// master gain, stereo balance, fade-in/fade-out, and registered audio effects.
/// </summary>
public sealed class MediaAudioMixNode : MediaComputeNode
{
    public const int MaxInputChannels = 8;
    public const string AudioOutputPort = "audio";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        BuildPorts();

    private readonly List<IMediaAudioProcessor> _processors = [];

    public MediaAudioMixNode(string id, string? name = null)
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public KeyframeTrack<float> MasterGainTrack { get; } = new(1f);

    public KeyframeTrack<float> MasterBalanceTrack { get; } = new(0f);

    public TimeSpan FadeInDuration { get; set; } = TimeSpan.Zero;

    public TimeSpan FadeOutDuration { get; set; } = TimeSpan.Zero;

    public TimeSpan TotalDuration { get; set; } = TimeSpan.Zero;

    public IList<IMediaAudioProcessor> Processors => _processors;

    public static string InputPortName(int channelIndex)
    {
        if (channelIndex is < 0 or >= MaxInputChannels)
        {
            throw new ArgumentOutOfRangeException(nameof(channelIndex));
        }
        return $"input{channelIndex}";
    }

    public override MediaComputeNode Clone()
    {
        var clone = new MediaAudioMixNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            FadeInDuration = FadeInDuration,
            FadeOutDuration = FadeOutDuration,
            TotalDuration = TotalDuration
        };
        clone.MasterGainTrack.DefaultValue = MasterGainTrack.DefaultValue;
        for (int i = 0; i < MasterGainTrack.Count; i++)
        {
            clone.MasterGainTrack.SetKeyframe(MasterGainTrack.Keyframes[i]);
        }
        clone.MasterBalanceTrack.DefaultValue = MasterBalanceTrack.DefaultValue;
        for (int i = 0; i < MasterBalanceTrack.Count; i++)
        {
            clone.MasterBalanceTrack.SetKeyframe(MasterBalanceTrack.Keyframes[i]);
        }
        for (int i = 0; i < _processors.Count; i++)
        {
            clone._processors.Add(_processors[i]);
        }
        return clone;
    }

    private static ReadOnlyCollection<MediaComputePort> BuildPorts()
    {
        var list = new MediaComputePort[MaxInputChannels + 1];
        for (int i = 0; i < MaxInputChannels; i++)
        {
            list[i] = new MediaComputePort(
                $"input{i}",
                MediaComputePortKind.AudioBuffer,
                MediaComputePortDirection.Input,
                IsRequired: i == 0);
        }
        list[MaxInputChannels] = new MediaComputePort(
            AudioOutputPort,
            MediaComputePortKind.AudioBuffer,
            MediaComputePortDirection.Output);
        return Array.AsReadOnly(list);
    }
}

/// <summary>
/// Terminal sink node defining the video and optional audio outputs of a
/// <see cref="MediaComputeGraph"/>.
/// </summary>
public sealed class MediaTimelineOutputNode : MediaComputeNode
{
    public const string VideoInputPort = "video";
    public const string AudioInputPort = "audio";

    private static readonly ReadOnlyCollection<MediaComputePort> s_ports =
        Array.AsReadOnly(
        [
            new MediaComputePort(VideoInputPort, MediaComputePortKind.VideoFrame, MediaComputePortDirection.Input, IsRequired: true),
            new MediaComputePort(AudioInputPort, MediaComputePortKind.AudioBuffer, MediaComputePortDirection.Input, IsRequired: false)
        ]);

    public MediaTimelineOutputNode(string id = "output", string? name = "Timeline Output")
        : base(id, name)
    {
    }

    public override IReadOnlyList<MediaComputePort> Ports => s_ports;

    public uint Width { get; set; } = 1280;

    public uint Height { get; set; } = 720;

    public uint FrameRateNumerator { get; set; } = 30;

    public uint FrameRateDenominator { get; set; } = 1;

    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(5);

    public override void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfZero(Width);
        ArgumentOutOfRangeException.ThrowIfZero(Height);
        ArgumentOutOfRangeException.ThrowIfZero(FrameRateNumerator);
        ArgumentOutOfRangeException.ThrowIfZero(FrameRateDenominator);
        if (Duration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Duration));
        }
    }

    public override MediaComputeNode Clone() =>
        new MediaTimelineOutputNode(Id, Name)
        {
            IsBypassed = IsBypassed,
            Width = Width,
            Height = Height,
            FrameRateNumerator = FrameRateNumerator,
            FrameRateDenominator = FrameRateDenominator,
            Duration = Duration
        };
}

/// <summary>
/// Mutable authoring container for a node-based GPU Audio/Video compute timeline DAG.
/// Call <see cref="Compile"/> to validate acyclicity, prune unreachable nodes,
/// allocate bounded transient GPU texture slots, and produce an immutable
/// <see cref="CompiledMediaComputeGraph"/> ready for real-time evaluation or export.
/// </summary>
public sealed class MediaComputeGraph
{
    private readonly List<MediaComputeNode> _nodes = [];
    private readonly Dictionary<string, MediaComputeNode> _nodesById = new(StringComparer.Ordinal);
    private readonly List<MediaComputeConnection> _connections = [];

    public IReadOnlyList<MediaComputeNode> Nodes => _nodes;

    public IReadOnlyList<MediaComputeConnection> Connections => _connections;

    public MediaComputeGraph AddNode(MediaComputeNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (_nodesById.ContainsKey(node.Id))
        {
            throw new InvalidOperationException(
                $"A compute node with ID '{node.Id}' already exists in this graph.");
        }
        _nodes.Add(node);
        _nodesById.Add(node.Id, node);
        return this;
    }

    public bool RemoveNode(string nodeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        if (!_nodesById.Remove(nodeId, out MediaComputeNode? node))
        {
            return false;
        }
        _nodes.Remove(node);
        _connections.RemoveAll(c =>
            string.Equals(c.SourceNodeId, nodeId, StringComparison.Ordinal) ||
            string.Equals(c.TargetNodeId, nodeId, StringComparison.Ordinal));
        return true;
    }

    public bool TryGetNode(string nodeId, out MediaComputeNode? node) =>
        _nodesById.TryGetValue(nodeId, out node);

    public TNode GetNode<TNode>(string nodeId)
        where TNode : MediaComputeNode
    {
        if (!_nodesById.TryGetValue(nodeId, out MediaComputeNode? node) || node is not TNode typed)
        {
            throw new KeyNotFoundException(
                $"Compute node '{nodeId}' of type '{typeof(TNode).Name}' was not found.");
        }
        return typed;
    }

    public MediaComputeGraph Connect(
        string sourceNodeId,
        string sourcePort,
        string targetNodeId,
        string targetPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePort);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetNodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPort);

        if (string.Equals(sourceNodeId, targetNodeId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Self-connection on node '{sourceNodeId}' is not permitted.");
        }
        if (!_nodesById.TryGetValue(sourceNodeId, out MediaComputeNode? srcNode))
        {
            throw new KeyNotFoundException($"Source node '{sourceNodeId}' was not found.");
        }
        if (!_nodesById.TryGetValue(targetNodeId, out MediaComputeNode? dstNode))
        {
            throw new KeyNotFoundException($"Target node '{targetNodeId}' was not found.");
        }
        if (!srcNode.TryGetPort(sourcePort, MediaComputePortDirection.Output, out MediaComputePort outPort))
        {
            throw new ArgumentException(
                $"Node '{sourceNodeId}' does not expose output port '{sourcePort}'.",
                nameof(sourcePort));
        }
        if (!dstNode.TryGetPort(targetPort, MediaComputePortDirection.Input, out MediaComputePort inPort))
        {
            throw new ArgumentException(
                $"Node '{targetNodeId}' does not expose input port '{targetPort}'.",
                nameof(targetPort));
        }
        if (outPort.Kind != inPort.Kind)
        {
            throw new InvalidOperationException(
                $"Incompatible port kinds: '{sourceNodeId}.{sourcePort}' ({outPort.Kind}) cannot connect to '{targetNodeId}.{targetPort}' ({inPort.Kind}).");
        }

        // Replace any existing writer targeting the same input port
        for (int index = _connections.Count - 1; index >= 0; index--)
        {
            MediaComputeConnection existing = _connections[index];
            if (string.Equals(existing.TargetNodeId, targetNodeId, StringComparison.Ordinal) &&
                string.Equals(existing.TargetPort, targetPort, StringComparison.Ordinal))
            {
                _connections.RemoveAt(index);
            }
        }

        _connections.Add(new MediaComputeConnection(sourceNodeId, sourcePort, targetNodeId, targetPort));
        return this;
    }

    public MediaComputeGraph ConnectVideo(string sourceNodeId, string targetNodeId, string targetPort = MediaColorGradeNode.VideoInputPort) =>
        Connect(sourceNodeId, MediaVideoSourceNode.VideoOutputPort, targetNodeId, targetPort);

    public MediaComputeGraph ConnectAudio(string sourceNodeId, string targetNodeId, string targetPort = MediaTimelineOutputNode.AudioInputPort) =>
        Connect(sourceNodeId, MediaAudioSourceNode.AudioOutputPort, targetNodeId, targetPort);

    public bool Disconnect(string targetNodeId, string targetPort)
    {
        int removed = _connections.RemoveAll(c =>
            string.Equals(c.TargetNodeId, targetNodeId, StringComparison.Ordinal) &&
            string.Equals(c.TargetPort, targetPort, StringComparison.Ordinal));
        return removed > 0;
    }

    public MediaComputeGraph Clone()
    {
        var clone = new MediaComputeGraph();
        for (int index = 0; index < _nodes.Count; index++)
        {
            clone.AddNode(_nodes[index].Clone());
        }
        for (int index = 0; index < _connections.Count; index++)
        {
            MediaComputeConnection c = _connections[index];
            clone._connections.Add(c);
        }
        return clone;
    }

    public CompiledMediaComputeGraph Compile() =>
        MediaComputeGraphCompiler.Compile(this);
}
