using System.Numerics;
using ProGPU.Media.Effects;
using ProGPU.Vector;
using Windows.Media.Editing;

namespace ProGPU.Media.Editing;

/// <summary>
/// Built-in reflection-free <see cref="IMediaEffectFactory"/> for attaching a
/// 3D LUT color-grading node through WinUI-shaped <c>VideoEffectDefinition</c>s.
/// </summary>
public sealed class MediaVideoLut3DEffectFactory : IMediaEffectFactory
{
    public const string CubeTextPropertyName = "CubeText";
    public const string PresetPropertyName = "Preset";
    public const string IntensityPropertyName = "Intensity";
    public const string InterpolationModePropertyName = "InterpolationMode";

    public MediaVideoLut3DEffectFactory(string activatableClassId = "ProGPU.Media.Editing.Lut3D")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("LUT3D can be activated only as a video effect.", nameof(descriptor));
        }

        ColorLut3D lut = ResolveLut(descriptor.Properties);
        float intensity = ReadFloat(descriptor.Properties, IntensityPropertyName, 1f, 0f, 1f);
        ColorLutInterpolationMode mode = ResolveInterpolation(descriptor.Properties);
        return new MediaVideoLut3DEffect(ActivatableClassId, lut, intensity, mode);
    }

    private static ColorLut3D ResolveLut(IReadOnlyDictionary<string, object?> props)
    {
        if (props.TryGetValue(CubeTextPropertyName, out object? cubeVal) &&
            cubeVal is string cubeText &&
            !string.IsNullOrWhiteSpace(cubeText))
        {
            return CubeLutParser.Parse(cubeText);
        }

        if (props.TryGetValue(PresetPropertyName, out object? presetVal) && presetVal is string preset)
        {
            return preset.Trim().ToLowerInvariant() switch
            {
                "identity" => ColorLut3D.CreateIdentity(),
                "invert" => ColorLut3D.CreateInverse(),
                "warmfilmic" or "warm-filmic" => ColorLut3D.CreateWarmFilmic(),
                "tealorange" or "teal-orange" => ColorLut3D.CreateTealOrange(),
                "monochrome" or "monochrome-contrast" => ColorLut3D.CreateMonochromeContrast(),
                _ => throw new ArgumentException($"Unknown LUT preset '{preset}'.")
            };
        }

        return ColorLut3D.CreateIdentity();
    }

    private static ColorLutInterpolationMode ResolveInterpolation(IReadOnlyDictionary<string, object?> props)
    {
        if (!props.TryGetValue(InterpolationModePropertyName, out object? raw) || raw is null)
        {
            return ColorLutInterpolationMode.Tetrahedral;
        }
        return raw switch
        {
            string s when s.Equals("trilinear", StringComparison.OrdinalIgnoreCase) => ColorLutInterpolationMode.Trilinear,
            string s when s.Equals("tetrahedral", StringComparison.OrdinalIgnoreCase) => ColorLutInterpolationMode.Tetrahedral,
            int n when Enum.IsDefined((ColorLutInterpolationMode)n) => (ColorLutInterpolationMode)n,
            _ => throw new ArgumentException("Unsupported LUT interpolation mode.")
        };
    }

    private static float ReadFloat(
        IReadOnlyDictionary<string, object?> props,
        string key,
        float fallback,
        float min,
        float max)
    {
        if (!props.TryGetValue(key, out object? raw) || raw is null)
        {
            return fallback;
        }
        float v = Convert.ToSingle(raw);
        if (!float.IsFinite(v) || v < min || v > max)
        {
            throw new ArgumentOutOfRangeException(key);
        }
        return v;
    }

    public sealed class MediaVideoLut3DEffect : IMediaEffect
    {
        internal MediaVideoLut3DEffect(
            string id,
            ColorLut3D lut,
            float intensity,
            ColorLutInterpolationMode interpolationMode)
        {
            Id = id;
            Lut = lut;
            Intensity = intensity;
            InterpolationMode = interpolationMode;
        }

        public string Id { get; }

        public MediaEffectKind Kind => MediaEffectKind.Video;

        public ColorLut3D Lut { get; }

        public float Intensity { get; }

        public ColorLutInterpolationMode InterpolationMode { get; }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Built-in reflection-free <see cref="IMediaEffectFactory"/> for optical-flow
/// retiming definitions.
/// </summary>
public sealed class MediaVideoOpticalFlowRetimeEffectFactory : IMediaEffectFactory
{
    public const string SpeedPropertyName = "Speed";
    public const string ModePropertyName = "Mode";

    public MediaVideoOpticalFlowRetimeEffectFactory(
        string activatableClassId = "ProGPU.Media.Editing.OpticalFlowRetime")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("OpticalFlowRetime can be activated only as a video effect.", nameof(descriptor));
        }

        double speed = 1d;
        if (descriptor.Properties.TryGetValue(SpeedPropertyName, out object? rawSpeed) && rawSpeed is not null)
        {
            speed = Convert.ToDouble(rawSpeed);
            if (!double.IsFinite(speed))
            {
                throw new ArgumentOutOfRangeException(SpeedPropertyName);
            }
        }

        OpticalFlowRetimeMode mode = OpticalFlowRetimeMode.OpticalFlowBidirectional;
        if (descriptor.Properties.TryGetValue(ModePropertyName, out object? rawMode) && rawMode is not null)
        {
            mode = rawMode switch
            {
                int n when Enum.IsDefined((OpticalFlowRetimeMode)n) => (OpticalFlowRetimeMode)n,
                string s when Enum.TryParse(s, ignoreCase: true, out OpticalFlowRetimeMode parsed) => parsed,
                _ => throw new ArgumentException("Unsupported OpticalFlowRetime mode.")
            };
        }

        return new MediaVideoOpticalFlowRetimeEffect(ActivatableClassId, speed, mode);
    }

    public sealed class MediaVideoOpticalFlowRetimeEffect : IMediaEffect
    {
        internal MediaVideoOpticalFlowRetimeEffect(
            string id,
            double speed,
            OpticalFlowRetimeMode mode)
        {
            Id = id;
            Speed = speed;
            Mode = mode;
        }

        public string Id { get; }

        public MediaEffectKind Kind => MediaEffectKind.Video;

        public double Speed { get; }

        public OpticalFlowRetimeMode Mode { get; }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Built-in reflection-free <see cref="IMediaEffectFactory"/> for SVG/vector
/// overlays backed by <see cref="ProGPU.Vector.PathGeometry"/>.
/// </summary>
public sealed class MediaVideoVectorOverlayEffectFactory : IMediaEffectFactory
{
    public const string SvgPathDataPropertyName = "SvgPathData";
    public const string FillColorRgbaHexPropertyName = "FillColorRgbaHex";
    public const string OpacityPropertyName = "Opacity";
    public const string PositionXPropertyName = "PositionX";
    public const string PositionYPropertyName = "PositionY";

    public MediaVideoVectorOverlayEffectFactory(
        string activatableClassId = "ProGPU.Media.Editing.VectorOverlay")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("VectorOverlay can be activated only as a video effect.", nameof(descriptor));
        }

        if (!descriptor.Properties.TryGetValue(SvgPathDataPropertyName, out object? rawSvg) ||
            rawSvg is not string svg ||
            string.IsNullOrWhiteSpace(svg))
        {
            throw new ArgumentException($"'{SvgPathDataPropertyName}' is required.");
        }

        PathGeometry path = PathGeometry.Parse(svg);
        uint rgbaHex = 0xFFFFFFFFu;
        if (descriptor.Properties.TryGetValue(FillColorRgbaHexPropertyName, out object? rawHex) && rawHex is not null)
        {
            rgbaHex = Convert.ToUInt32(rawHex);
        }

        float opacity = 1f;
        if (descriptor.Properties.TryGetValue(OpacityPropertyName, out object? rawOp) && rawOp is not null)
        {
            opacity = Math.Clamp(Convert.ToSingle(rawOp), 0f, 1f);
        }

        float posX = descriptor.Properties.TryGetValue(PositionXPropertyName, out object? rawX) && rawX is not null
            ? Convert.ToSingle(rawX)
            : 0f;
        float posY = descriptor.Properties.TryGetValue(PositionYPropertyName, out object? rawY) && rawY is not null
            ? Convert.ToSingle(rawY)
            : 0f;

        var element = new KeyframedVectorOverlayElement(
            "effect-vector",
            path,
            new SolidColorBrush(rgbaHex));
        element.PositionTrack.DefaultValue = new Vector2(posX, posY);
        element.OpacityTrack.DefaultValue = opacity;

        return new MediaVideoVectorOverlayEffect(ActivatableClassId, element);
    }

    public sealed class MediaVideoVectorOverlayEffect : IMediaEffect
    {
        internal MediaVideoVectorOverlayEffect(string id, KeyframedVectorOverlayElement element)
        {
            Id = id;
            Element = element;
        }

        public string Id { get; }

        public MediaEffectKind Kind => MediaEffectKind.Video;

        public KeyframedVectorOverlayElement Element { get; }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Fluent builder and converter bridging WinUI-shaped <see cref="MediaComposition"/>
/// timelines into editable <see cref="MediaComputeGraph"/> DAGs.
/// </summary>
public static class MediaComputeGraphBuilder
{
    /// <summary>
    /// Materializes a <see cref="MediaComputeGraph"/> representing the primary video
    /// clip, overlay layers, and background audio tracks of <paramref name="composition"/>.
    /// If <paramref name="composition"/> already owns a <see cref="MediaComposition.ProGpuComputeGraph"/>,
    /// returns an independent clone of that graph.
    /// </summary>
    public static MediaComputeGraph FromComposition(
        MediaComposition composition,
        uint defaultWidth = 1280,
        uint defaultHeight = 720)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (composition.ProGpuComputeGraph is { } existing)
        {
            return existing.Clone();
        }

        var graph = new MediaComputeGraph();
        uint width = defaultWidth;
        uint height = defaultHeight;
        uint fpsNum = 30;
        uint fpsDen = 1;

        if (composition.Clips.Count == 0)
        {
            var blank = new MediaVideoSourceNode("video-blank")
            {
                SolidArgbColor = 0xFF000000u,
                Duration = TimeSpan.FromSeconds(1)
            };
            var output = new MediaTimelineOutputNode("output")
            {
                Width = width,
                Height = height,
                FrameRateNumerator = fpsNum,
                FrameRateDenominator = fpsDen,
                Duration = TimeSpan.FromSeconds(1)
            };
            graph.AddNode(blank).AddNode(output).ConnectVideo(blank.Id, output.Id);
            return graph;
        }

        MediaClip first = composition.Clips[0];
        var videoProps = first.GetVideoEncodingProperties();
        if (videoProps.Width > 0 && videoProps.Height > 0)
        {
            width = videoProps.Width;
            height = videoProps.Height;
        }
        if (videoProps.FrameRate.Numerator > 0 && videoProps.FrameRate.Denominator > 0)
        {
            fpsNum = videoProps.FrameRate.Numerator;
            fpsDen = videoProps.FrameRate.Denominator;
        }

        var primarySource = new MediaVideoSourceNode("clip-0")
        {
            SourceUri = first.ProGpuSourceUri,
            SolidArgbColor = first.ProGpuColor is { } col
                ? (uint)col.A << 24 | (uint)col.R << 16 | (uint)col.G << 8 | col.B
                : null,
            StartTime = TimeSpan.Zero,
            Duration = first.TrimmedDuration > TimeSpan.Zero ? first.TrimmedDuration : TimeSpan.FromSeconds(1),
            TrimStart = first.TrimTimeFromStart,
            SourceFrameRateNumerator = fpsNum,
            SourceFrameRateDenominator = fpsDen
        };
        graph.AddNode(primarySource);
        string currentVideoId = primarySource.Id;

        int overlayIndex = 0;
        for (int layerIdx = 0; layerIdx < composition.OverlayLayers.Count; layerIdx++)
        {
            MediaOverlayLayer layer = composition.OverlayLayers[layerIdx];
            for (int ovIdx = 0; ovIdx < layer.Overlays.Count; ovIdx++)
            {
                MediaOverlay overlay = layer.Overlays[ovIdx];
                string ovSrcId = $"overlay-src-{overlayIndex}";
                string compId = $"overlay-comp-{overlayIndex}";
                var ovSrc = new MediaVideoSourceNode(ovSrcId)
                {
                    SourceUri = overlay.Clip.ProGpuSourceUri,
                    SolidArgbColor = overlay.Clip.ProGpuColor is { } oc
                        ? (uint)oc.A << 24 | (uint)oc.R << 16 | (uint)oc.G << 8 | oc.B
                        : null,
                    StartTime = overlay.Delay,
                    Duration = overlay.Clip.TrimmedDuration > TimeSpan.Zero
                        ? overlay.Clip.TrimmedDuration
                        : TimeSpan.FromSeconds(1),
                    TrimStart = overlay.Clip.TrimTimeFromStart
                };
                var comp = new MediaCompositeNode(compId);
                float normW = overlay.Position.Width > 0 ? (float)(overlay.Position.Width / width) : 1f;
                float normH = overlay.Position.Height > 0 ? (float)(overlay.Position.Height / height) : 1f;
                float normX = (float)(overlay.Position.X / width);
                float normY = (float)(overlay.Position.Y / height);
                comp.DestinationRectTrack.DefaultValue = new Vector4(normX, normY, normW, normH);
                comp.OpacityTrack.DefaultValue = (float)overlay.Opacity;

                graph.AddNode(ovSrc).AddNode(comp);
                graph.Connect(currentVideoId, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.BackgroundInputPort);
                graph.Connect(ovSrcId, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.ForegroundInputPort);
                currentVideoId = compId;
                overlayIndex++;
            }
        }

        var timelineOutput = new MediaTimelineOutputNode("output")
        {
            Width = width,
            Height = height,
            FrameRateNumerator = fpsNum,
            FrameRateDenominator = fpsDen,
            Duration = composition.Duration > TimeSpan.Zero ? composition.Duration : TimeSpan.FromSeconds(1)
        };
        graph.AddNode(timelineOutput);
        graph.ConnectVideo(currentVideoId, timelineOutput.Id);

        if (composition.BackgroundAudioTracks.Count > 0)
        {
            int count = Math.Min(composition.BackgroundAudioTracks.Count, MediaAudioMixNode.MaxInputChannels);
            var mix = new MediaAudioMixNode("audio-mix")
            {
                TotalDuration = timelineOutput.Duration
            };
            graph.AddNode(mix);
            for (int i = 0; i < count; i++)
            {
                BackgroundAudioTrack track = composition.BackgroundAudioTracks[i];
                var audioSrc = new MediaAudioSourceNode($"audio-bg-{i}")
                {
                    SourceUri = track.ProGpuSourceUri,
                    Delay = track.Delay,
                    TrimStart = track.TrimTimeFromStart,
                    Duration = track.TrimmedDuration > TimeSpan.Zero ? track.TrimmedDuration : TimeSpan.MaxValue
                };
                audioSrc.GainTrack.DefaultValue = (float)track.Volume;
                graph.AddNode(audioSrc);
                graph.ConnectAudio(audioSrc.Id, mix.Id, MediaAudioMixNode.InputPortName(i));
            }
            graph.ConnectAudio(mix.Id, timelineOutput.Id);
        }

        return graph;
    }
}
