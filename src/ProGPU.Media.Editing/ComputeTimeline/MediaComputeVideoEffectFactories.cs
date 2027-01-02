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
    /// Materializes a <see cref="MediaComputeGraph"/> representing all sequential
    /// video clips (including clip effects and ProGPU color metadata), timed overlay
    /// layers, embedded clip audio tracks, and background audio tracks of
    /// <paramref name="composition"/>. If <paramref name="composition"/> already owns
    /// a <see cref="MediaComposition.ProGpuComputeGraph"/>, returns an independent
    /// clone of that graph.
    /// </summary>
    public static MediaComputeGraph FromComposition(
        MediaComposition composition,
        uint defaultWidth = 1280,
        uint defaultHeight = 720,
        MediaEffectRegistry? effects = null)
    {
        ArgumentNullException.ThrowIfNull(composition);
        if (composition.ProGpuComputeGraph is { } existing)
        {
            return existing.Clone();
        }

        MediaEffectRegistry registry = effects ?? MediaEffectRegistry.Default;
        var graph = new MediaComputeGraph();
        uint width = defaultWidth;
        uint height = defaultHeight;
        uint fpsNum = 30;
        uint fpsDen = 1;

        if (composition.Clips.Count == 0)
        {
            TimeSpan blankDuration = composition.Duration > TimeSpan.Zero
                ? composition.Duration
                : TimeSpan.FromSeconds(1);
            var blank = new MediaVideoSourceNode("video-blank")
            {
                SolidArgbColor = 0xFF000000u,
                Duration = blankDuration
            };
            var output = new MediaTimelineOutputNode("output")
            {
                Width = width,
                Height = height,
                FrameRateNumerator = fpsNum,
                FrameRateDenominator = fpsDen,
                Duration = blankDuration
            };
            graph.AddNode(blank).AddNode(output).ConnectVideo(blank.Id, output.Id);
            AttachAudioTracks(graph, output, composition, [], blankDuration);
            return graph;
        }

        // Resolve canonical canvas size and frame rate from the first clip that specifies them
        for (int i = 0; i < composition.Clips.Count; i++)
        {
            var vp = composition.Clips[i].GetVideoEncodingProperties();
            if (vp.Width > 0 && vp.Height > 0 && width == defaultWidth && height == defaultHeight)
            {
                width = vp.Width;
                height = vp.Height;
            }
            if (vp.FrameRate.Numerator > 0 && vp.FrameRate.Denominator > 0 && fpsNum == 30 && fpsDen == 1)
            {
                fpsNum = vp.FrameRate.Numerator;
                fpsDen = vp.FrameRate.Denominator;
            }
        }

        bool multiClip = composition.Clips.Count > 1;
        string? currentVideoId = null;
        TimeSpan timelineCursor = TimeSpan.Zero;
        var clipAudioNodes = new List<MediaAudioSourceNode>();

        for (int clipIdx = 0; clipIdx < composition.Clips.Count; clipIdx++)
        {
            MediaClip clip = composition.Clips[clipIdx];
            var clipVideoProps = clip.GetVideoEncodingProperties();
            uint clipFpsNum = clipVideoProps.FrameRate.Numerator > 0 ? clipVideoProps.FrameRate.Numerator : fpsNum;
            uint clipFpsDen = clipVideoProps.FrameRate.Denominator > 0 ? clipVideoProps.FrameRate.Denominator : fpsDen;
            TimeSpan clipDuration = clip.TrimmedDuration > TimeSpan.Zero
                ? clip.TrimmedDuration
                : TimeSpan.FromSeconds(1);

            var clipSource = new MediaVideoSourceNode($"clip-{clipIdx}")
            {
                SourceUri = clip.ProGpuSourceUri,
                SolidArgbColor = clip.ProGpuColor is { } col
                    ? (uint)col.A << 24 | (uint)col.R << 16 | (uint)col.G << 8 | col.B
                    : null,
                OutOfRangeBehavior = multiClip
                    ? MediaVideoOutOfRangeBehavior.Transparent
                    : MediaVideoOutOfRangeBehavior.HoldEdgeFrame,
                StartTime = timelineCursor,
                Duration = clipDuration,
                TrimStart = clip.TrimTimeFromStart,
                SourceFrameRateNumerator = clipFpsNum,
                SourceFrameRateDenominator = clipFpsDen
            };
            graph.AddNode(clipSource);
            string clipTailId = LowerClipVideoEffects(graph, clip, clipSource.Id, $"clip-{clipIdx}", registry);

            if (currentVideoId is null)
            {
                currentVideoId = clipTailId;
            }
            else
            {
                string compId = $"clip-comp-{clipIdx}";
                var comp = new MediaCompositeNode(compId)
                {
                    BlendMode = MediaComputeBlendMode.SrcOver
                };
                comp.DestinationRectTrack.DefaultValue = new Vector4(0f, 0f, 1f, 1f);
                comp.OpacityTrack.DefaultValue = 1f;
                graph.AddNode(comp);
                graph.Connect(currentVideoId, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.BackgroundInputPort);
                graph.Connect(clipTailId, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.ForegroundInputPort);
                currentVideoId = compId;
            }

            if (clip.ProGpuSourceUri is not null &&
                clip.EmbeddedAudioTracks.Count > 0 &&
                clip.Volume > 0d)
            {
                var embeddedAudio = new MediaAudioSourceNode($"audio-clip-{clipIdx}")
                {
                    SourceUri = clip.ProGpuSourceUri,
                    Delay = timelineCursor,
                    TrimStart = clip.TrimTimeFromStart,
                    Duration = clipDuration
                };
                embeddedAudio.GainTrack.DefaultValue = (float)clip.Volume;
                clipAudioNodes.Add(embeddedAudio);
            }

            timelineCursor += clipDuration;
        }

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
                    OutOfRangeBehavior = MediaVideoOutOfRangeBehavior.Transparent,
                    StartTime = overlay.Delay,
                    Duration = overlay.Clip.TrimmedDuration > TimeSpan.Zero
                        ? overlay.Clip.TrimmedDuration
                        : TimeSpan.FromSeconds(1),
                    TrimStart = overlay.Clip.TrimTimeFromStart,
                    SourceFrameRateNumerator = fpsNum,
                    SourceFrameRateDenominator = fpsDen
                };
                graph.AddNode(ovSrc);
                string ovTailId = LowerClipVideoEffects(graph, overlay.Clip, ovSrc.Id, $"overlay-{overlayIndex}", registry);

                var comp = new MediaCompositeNode(compId);
                float normW = overlay.Position.Width > 0 ? (float)(overlay.Position.Width / width) : 1f;
                float normH = overlay.Position.Height > 0 ? (float)(overlay.Position.Height / height) : 1f;
                float normX = (float)(overlay.Position.X / width);
                float normY = (float)(overlay.Position.Y / height);
                comp.DestinationRectTrack.DefaultValue = new Vector4(normX, normY, normW, normH);
                comp.OpacityTrack.DefaultValue = (float)overlay.Opacity;

                graph.AddNode(comp);
                graph.Connect(currentVideoId!, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.BackgroundInputPort);
                graph.Connect(ovTailId, MediaVideoSourceNode.VideoOutputPort, compId, MediaCompositeNode.ForegroundInputPort);
                currentVideoId = compId;
                overlayIndex++;
            }
        }

        TimeSpan totalDuration = composition.Duration > TimeSpan.Zero
            ? composition.Duration
            : (timelineCursor > TimeSpan.Zero ? timelineCursor : TimeSpan.FromSeconds(1));
        var timelineOutput = new MediaTimelineOutputNode("output")
        {
            Width = width,
            Height = height,
            FrameRateNumerator = fpsNum,
            FrameRateDenominator = fpsDen,
            Duration = totalDuration
        };
        graph.AddNode(timelineOutput);
        graph.ConnectVideo(currentVideoId!, timelineOutput.Id);

        AttachAudioTracks(graph, timelineOutput, composition, clipAudioNodes, totalDuration);
        return graph;
    }

    private static string LowerClipVideoEffects(
        MediaComputeGraph graph,
        MediaClip clip,
        string upstreamId,
        string prefix,
        MediaEffectRegistry registry)
    {
        string tail = upstreamId;

        // 1. Honor ProGPU saturation/grayscale UserData hints on MediaClip
        bool hasUserColor = false;
        float userSaturation = 1f;
        float userGrayscale = 0f;
        if (clip.UserData.TryGetValue("progpu.saturation", out string? satText) &&
            float.TryParse(satText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float satVal) &&
            float.IsFinite(satVal))
        {
            userSaturation = Math.Clamp(satVal, 0f, 2f);
            hasUserColor = true;
        }
        if (clip.UserData.TryGetValue("progpu.grayscale", out string? grayText) &&
            float.TryParse(grayText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float grayVal) &&
            float.IsFinite(grayVal))
        {
            userGrayscale = Math.Clamp(grayVal, 0f, 1f);
            hasUserColor = true;
        }
        if (hasUserColor)
        {
            var metaGrade = new MediaColorGradeNode($"{prefix}-meta-grade");
            metaGrade.SaturationTrack.DefaultValue = userSaturation;
            metaGrade.GrayscaleTrack.DefaultValue = userGrayscale;
            graph.AddNode(metaGrade);
            graph.ConnectVideo(tail, metaGrade.Id);
            tail = metaGrade.Id;
        }

        // 2. Lower ordered clip VideoEffectDefinitions into typed GPU compute nodes
        for (int fxIdx = 0; fxIdx < clip.VideoEffectDefinitions.Count; fxIdx++)
        {
            var def = clip.VideoEffectDefinitions[fxIdx];
            var props = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, object?> kvp in def.Properties)
            {
                props[kvp.Key] = kvp.Value;
            }
            var descriptor = new MediaEffectDescriptor(def.ActivatableClassId, MediaEffectKind.Video, props);
            IMediaEffect? effect = null;
            if (!registry.TryCreate(descriptor, out effect))
            {
                effect = TryCreateBuiltInComputeEffect(in descriptor);
            }

            if (effect is null)
            {
                continue;
            }

            try
            {
                switch (effect)
                {
                    case MediaVideoLut3DEffectFactory.MediaVideoLut3DEffect lutFx:
                    {
                        var node = new MediaColorGradeNode($"{prefix}-fx-{fxIdx}-lut")
                        {
                            Lut = lutFx.Lut,
                            InterpolationMode = lutFx.InterpolationMode
                        };
                        node.LutIntensityTrack.DefaultValue = lutFx.Intensity;
                        graph.AddNode(node);
                        graph.ConnectVideo(tail, node.Id);
                        tail = node.Id;
                        break;
                    }

                    case MediaVideoOpticalFlowRetimeEffectFactory.MediaVideoOpticalFlowRetimeEffect retimeFx:
                    {
                        var node = new MediaOpticalFlowRetimeNode(
                            $"{prefix}-fx-{fxIdx}-retime",
                            new RetimingCurve(retimeFx.Speed))
                        {
                            Mode = retimeFx.Mode
                        };
                        graph.AddNode(node);
                        graph.ConnectVideo(tail, node.Id);
                        tail = node.Id;
                        break;
                    }

                    case MediaVideoVectorOverlayEffectFactory.MediaVideoVectorOverlayEffect vecFx:
                    {
                        var node = new MediaVectorOverlayNode($"{prefix}-fx-{fxIdx}-vec");
                        node.Elements.Add(vecFx.Element.Clone());
                        graph.AddNode(node);
                        graph.ConnectVideo(tail, node.Id);
                        tail = node.Id;
                        break;
                    }

                    case IMediaVideoGraphEffect graphFx:
                    {
                        MediaVideoGraphEffectState state = graphFx.CaptureState();
                        if (state.Kind == MediaVideoGraphEffectKind.GaussianBlur)
                        {
                            var blurNode = new MediaBlurNode($"{prefix}-fx-{fxIdx}-blur")
                            {
                                KernelType = MediaBlurKernelType.Gaussian
                            };
                            blurNode.SigmaTrack.DefaultValue = state.BlurStandardDeviation;
                            graph.AddNode(blurNode);
                            graph.ConnectVideo(tail, blurNode.Id);
                            tail = blurNode.Id;
                        }
                        else if (state.Kind == MediaVideoGraphEffectKind.ColorTransform)
                        {
                            var colorNode = new MediaColorGradeNode($"{prefix}-fx-{fxIdx}-color");
                            colorNode.BrightnessTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.BrightnessPropertyName, 0f, -1f, 1f);
                            colorNode.ContrastTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.ContrastPropertyName, 1f, 0f, 2f);
                            colorNode.SaturationTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.SaturationPropertyName, 1f, 0f, 2f);
                            colorNode.GrayscaleTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.GrayscalePropertyName, 0f, 0f, 1f);
                            colorNode.SepiaTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.SepiaPropertyName, 0f, 0f, 1f);
                            colorNode.InvertTrack.DefaultValue = ReadOptionalFloat(props, MediaVideoColorEffectFactory.InvertPropertyName, 0f, 0f, 1f);
                            graph.AddNode(colorNode);
                            graph.ConnectVideo(tail, colorNode.Id);
                            tail = colorNode.Id;
                        }
                        break;
                    }
                }
            }
            finally
            {
                effect.Dispose();
            }
        }

        return tail;
    }

    private static IMediaEffect? TryCreateBuiltInComputeEffect(in MediaEffectDescriptor descriptor)
    {
        try
        {
            return descriptor.ActivatableClassId switch
            {
                "ProGPU.Media.Editing.Lut3D" => new MediaVideoLut3DEffectFactory().Create(in descriptor),
                "ProGPU.Media.Editing.OpticalFlowRetime" => new MediaVideoOpticalFlowRetimeEffectFactory().Create(in descriptor),
                "ProGPU.Media.Editing.VectorOverlay" => new MediaVideoVectorOverlayEffectFactory().Create(in descriptor),
                _ => null
            };
        }
        catch
        {
            return null;
        }
    }

    private static float ReadOptionalFloat(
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
        try
        {
            float v = Convert.ToSingle(raw);
            return float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
        }
        catch
        {
            return fallback;
        }
    }

    private static void AttachAudioTracks(
        MediaComputeGraph graph,
        MediaTimelineOutputNode timelineOutput,
        MediaComposition composition,
        List<MediaAudioSourceNode> clipAudioNodes,
        TimeSpan totalDuration)
    {
        var allAudioSources = new List<MediaAudioSourceNode>(clipAudioNodes.Count + composition.BackgroundAudioTracks.Count);
        for (int i = 0; i < clipAudioNodes.Count; i++)
        {
            allAudioSources.Add(clipAudioNodes[i]);
        }
        for (int i = 0; i < composition.BackgroundAudioTracks.Count; i++)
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
            allAudioSources.Add(audioSrc);
        }

        if (allAudioSources.Count == 0)
        {
            return;
        }

        for (int i = 0; i < allAudioSources.Count; i++)
        {
            graph.AddNode(allAudioSources[i]);
        }

        // Cascade MediaAudioMixNodes if more than MaxInputChannels audio tracks exist
        var currentLevelIds = new List<string>(allAudioSources.Count);
        for (int i = 0; i < allAudioSources.Count; i++)
        {
            currentLevelIds.Add(allAudioSources[i].Id);
        }

        int mixIndex = 0;
        while (currentLevelIds.Count > MediaAudioMixNode.MaxInputChannels)
        {
            var nextLevelIds = new List<string>();
            for (int offset = 0; offset < currentLevelIds.Count; offset += MediaAudioMixNode.MaxInputChannels)
            {
                int chunkCount = Math.Min(MediaAudioMixNode.MaxInputChannels, currentLevelIds.Count - offset);
                var subMix = new MediaAudioMixNode($"audio-submix-{mixIndex++}")
                {
                    TotalDuration = totalDuration
                };
                graph.AddNode(subMix);
                for (int c = 0; c < chunkCount; c++)
                {
                    graph.ConnectAudio(currentLevelIds[offset + c], subMix.Id, MediaAudioMixNode.InputPortName(c));
                }
                nextLevelIds.Add(subMix.Id);
            }
            currentLevelIds = nextLevelIds;
        }

        var masterMix = new MediaAudioMixNode("audio-mix")
        {
            TotalDuration = totalDuration
        };
        graph.AddNode(masterMix);
        for (int i = 0; i < currentLevelIds.Count; i++)
        {
            graph.ConnectAudio(currentLevelIds[i], masterMix.Id, MediaAudioMixNode.InputPortName(i));
        }
        graph.ConnectAudio(masterMix.Id, timelineOutput.Id);
    }
}
