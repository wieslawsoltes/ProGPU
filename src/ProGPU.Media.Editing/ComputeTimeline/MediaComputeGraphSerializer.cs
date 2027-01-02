using System.Numerics;
using System.Text;
using System.Text.Json;
using ProGPU.Vector;

namespace ProGPU.Media.Editing;

/// <summary>
/// Reflection-free, AOT-safe JSON serializer for <see cref="MediaComputeGraph"/>.
/// Preserves every node, connection, keyframe track (with interpolation and cubic
/// Bézier control points), retiming curve, 3D LUT payload, and shared
/// <see cref="ProGPU.Vector.PathGeometry"/>/<see cref="Brush"/>/<see cref="Pen"/> definition.
/// </summary>
public static class MediaComputeGraphSerializer
{
    public const int FormatVersion = 1;

    public static string Serialize(MediaComputeGraph graph, bool indented = false)
    {
        ArgumentNullException.ThrowIfNull(graph);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented }))
        {
            WriteGraph(writer, graph);
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static MediaComputeGraph Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using JsonDocument doc = JsonDocument.Parse(json);
        return ReadGraph(doc.RootElement);
    }

    internal static void WriteGraph(Utf8JsonWriter writer, MediaComputeGraph graph)
    {
        writer.WriteStartObject();
        writer.WriteNumber("version", FormatVersion);

        writer.WriteStartArray("nodes");
        for (int index = 0; index < graph.Nodes.Count; index++)
        {
            WriteNode(writer, graph.Nodes[index]);
        }
        writer.WriteEndArray();

        writer.WriteStartArray("connections");
        for (int index = 0; index < graph.Connections.Count; index++)
        {
            MediaComputeConnection c = graph.Connections[index];
            writer.WriteStartObject();
            writer.WriteString("sourceNodeId", c.SourceNodeId);
            writer.WriteString("sourcePort", c.SourcePort);
            writer.WriteString("targetNodeId", c.TargetNodeId);
            writer.WriteString("targetPort", c.TargetPort);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteEndObject();
    }

    internal static MediaComputeGraph ReadGraph(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("version", out JsonElement ver) ||
            ver.GetInt32() != FormatVersion)
        {
            throw new InvalidDataException("Unsupported MediaComputeGraph JSON format version.");
        }

        var graph = new MediaComputeGraph();
        if (!root.TryGetProperty("nodes", out JsonElement nodesEl) || nodesEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("MediaComputeGraph JSON is missing a 'nodes' array.");
        }
        foreach (JsonElement nodeEl in nodesEl.EnumerateArray())
        {
            graph.AddNode(ReadNode(nodeEl));
        }

        if (root.TryGetProperty("connections", out JsonElement connEl))
        {
            if (connEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("'connections' must be an array.");
            }
            foreach (JsonElement c in connEl.EnumerateArray())
            {
                graph.Connect(
                    ReadRequiredString(c, "sourceNodeId"),
                    ReadRequiredString(c, "sourcePort"),
                    ReadRequiredString(c, "targetNodeId"),
                    ReadRequiredString(c, "targetPort"));
            }
        }

        return graph;
    }

    private static void WriteNode(Utf8JsonWriter writer, MediaComputeNode node)
    {
        writer.WriteStartObject();
        writer.WriteString("id", node.Id);
        writer.WriteString("name", node.Name);
        writer.WriteBoolean("isBypassed", node.IsBypassed);

        switch (node)
        {
            case MediaVideoSourceNode src:
                writer.WriteString("kind", "VideoSource");
                if (src.SourceKey is not null) writer.WriteString("sourceKey", src.SourceKey);
                if (src.SourceUri is not null) writer.WriteString("sourceUri", src.SourceUri.AbsoluteUri);
                if (src.SolidArgbColor is uint argb) writer.WriteNumber("solidArgbColor", argb);
                writer.WriteNumber("startTimeTicks", src.StartTime.Ticks);
                writer.WriteNumber("durationTicks", src.Duration.Ticks);
                writer.WriteNumber("trimStartTicks", src.TrimStart.Ticks);
                writer.WriteNumber("fpsNum", src.SourceFrameRateNumerator);
                writer.WriteNumber("fpsDen", src.SourceFrameRateDenominator);
                writer.WriteNumber("outOfRangeBehavior", (int)src.OutOfRangeBehavior);
                break;

            case MediaColorGradeNode grade:
                writer.WriteString("kind", "ColorGrade");
                writer.WriteNumber("interpolationMode", (int)grade.InterpolationMode);
                writer.WriteNumber("colorSpaceMode", (int)grade.ColorSpaceMode);
                if (grade.Lut is { } lut)
                {
                    writer.WriteString("lutCube", CubeLutParser.Serialize(lut));
                }
                WriteFloatTrack(writer, "lutIntensity", grade.LutIntensityTrack);
                WriteFloatTrack(writer, "exposureStops", grade.ExposureStopsTrack);
                WriteFloatTrack(writer, "temperature", grade.TemperatureTrack);
                WriteFloatTrack(writer, "tint", grade.TintTrack);
                WriteVector3Track(writer, "lift", grade.LiftTrack);
                WriteVector3Track(writer, "gamma", grade.GammaTrack);
                WriteVector3Track(writer, "gain", grade.GainTrack);
                WriteFloatTrack(writer, "brightness", grade.BrightnessTrack);
                WriteFloatTrack(writer, "contrast", grade.ContrastTrack);
                WriteFloatTrack(writer, "saturation", grade.SaturationTrack);
                WriteFloatTrack(writer, "grayscale", grade.GrayscaleTrack);
                WriteFloatTrack(writer, "sepia", grade.SepiaTrack);
                WriteFloatTrack(writer, "invert", grade.InvertTrack);
                break;

            case MediaOpticalFlowRetimeNode flow:
                writer.WriteString("kind", "OpticalFlowRetime");
                writer.WriteNumber("mode", (int)flow.Mode);
                WriteRetimingCurve(writer, "retimingCurve", flow.RetimingCurve);
                writer.WriteStartObject("quality");
                writer.WriteNumber("pyramidLevels", flow.Quality.PyramidLevels);
                writer.WriteNumber("searchRadius", flow.Quality.SearchRadius);
                writer.WriteNumber("patchRadius", flow.Quality.PatchRadius);
                writer.WriteNumber("gradientWeight", flow.Quality.GradientWeight);
                writer.WriteNumber("regularizationWeight", flow.Quality.RegularizationWeight);
                writer.WriteNumber("maxDisplacementPixels", flow.Quality.MaxDisplacementPixels);
                writer.WriteNumber("smoothingRadius", flow.Quality.SmoothingRadius);
                writer.WriteNumber("spatialSigma", flow.Quality.SpatialSigma);
                writer.WriteNumber("rangeSigma", flow.Quality.RangeSigma);
                writer.WriteNumber("flowSigma", flow.Quality.FlowSigma);
                writer.WriteNumber("occlusionThreshold", flow.Quality.OcclusionThreshold);
                writer.WriteNumber("flowScale", flow.Quality.FlowScale);
                writer.WriteEndObject();
                break;

            case MediaVectorOverlayNode vec:
                writer.WriteString("kind", "VectorOverlay");
                writer.WriteStartArray("elements");
                for (int i = 0; i < vec.Elements.Count; i++)
                {
                    WriteVectorElement(writer, vec.Elements[i]);
                }
                writer.WriteEndArray();
                break;

            case MediaCompositeNode comp:
                writer.WriteString("kind", "Composite");
                writer.WriteNumber("blendMode", (int)comp.BlendMode);
                WriteVector4Track(writer, "destinationRect", comp.DestinationRectTrack);
                WriteFloatTrack(writer, "opacity", comp.OpacityTrack);
                break;

            case MediaBlurNode blur:
                writer.WriteString("kind", "Blur");
                writer.WriteNumber("kernelType", (int)blur.KernelType);
                WriteFloatTrack(writer, "sigma", blur.SigmaTrack);
                break;

            case MediaAudioSourceNode audioSrc:
                writer.WriteString("kind", "AudioSource");
                if (audioSrc.SourceKey is not null) writer.WriteString("sourceKey", audioSrc.SourceKey);
                if (audioSrc.SourceUri is not null) writer.WriteString("sourceUri", audioSrc.SourceUri.AbsoluteUri);
                writer.WriteNumber("delayTicks", audioSrc.Delay.Ticks);
                writer.WriteNumber("trimStartTicks", audioSrc.TrimStart.Ticks);
                writer.WriteNumber("durationTicks", audioSrc.Duration.Ticks);
                writer.WriteBoolean("preservePitch", audioSrc.PreservePitch);
                if (audioSrc.RetimingCurve is { } audioCurve)
                {
                    WriteRetimingCurve(writer, "retimingCurve", audioCurve);
                }
                WriteFloatTrack(writer, "gain", audioSrc.GainTrack);
                WriteFloatTrack(writer, "balance", audioSrc.BalanceTrack);
                break;

            case MediaAudioMixNode mix:
                writer.WriteString("kind", "AudioMix");
                writer.WriteNumber("fadeInTicks", mix.FadeInDuration.Ticks);
                writer.WriteNumber("fadeOutTicks", mix.FadeOutDuration.Ticks);
                writer.WriteNumber("totalDurationTicks", mix.TotalDuration.Ticks);
                WriteFloatTrack(writer, "masterGain", mix.MasterGainTrack);
                WriteFloatTrack(writer, "masterBalance", mix.MasterBalanceTrack);
                break;

            case MediaTimelineOutputNode output:
                writer.WriteString("kind", "TimelineOutput");
                writer.WriteNumber("width", output.Width);
                writer.WriteNumber("height", output.Height);
                writer.WriteNumber("fpsNum", output.FrameRateNumerator);
                writer.WriteNumber("fpsDen", output.FrameRateDenominator);
                writer.WriteNumber("durationTicks", output.Duration.Ticks);
                break;

            default:
                throw new NotSupportedException($"Unsupported MediaComputeNode type '{node.GetType().FullName}'.");
        }

        writer.WriteEndObject();
    }

    private static MediaComputeNode ReadNode(JsonElement el)
    {
        string kind = ReadRequiredString(el, "kind");
        string id = ReadRequiredString(el, "id");
        string name = el.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? id : id;
        bool isBypassed = el.TryGetProperty("isBypassed", out JsonElement bypEl) && bypEl.GetBoolean();

        MediaComputeNode node = kind switch
        {
            "VideoSource" => ReadVideoSource(el, id, name),
            "ColorGrade" => ReadColorGrade(el, id, name),
            "OpticalFlowRetime" => ReadOpticalFlow(el, id, name),
            "VectorOverlay" => ReadVectorOverlay(el, id, name),
            "Composite" => ReadComposite(el, id, name),
            "Blur" => ReadBlur(el, id, name),
            "AudioSource" => ReadAudioSource(el, id, name),
            "AudioMix" => ReadAudioMix(el, id, name),
            "TimelineOutput" => ReadTimelineOutput(el, id, name),
            _ => throw new InvalidDataException($"Unknown MediaComputeNode kind '{kind}'.")
        };
        node.IsBypassed = isBypassed;
        return node;
    }

    private static MediaVideoSourceNode ReadVideoSource(JsonElement el, string id, string name)
    {
        var node = new MediaVideoSourceNode(id, name);
        if (el.TryGetProperty("sourceKey", out JsonElement sk)) node.SourceKey = sk.GetString();
        if (el.TryGetProperty("sourceUri", out JsonElement su) &&
            Uri.TryCreate(su.GetString(), UriKind.Absolute, out Uri? uri))
        {
            node.SourceUri = uri;
        }
        if (el.TryGetProperty("solidArgbColor", out JsonElement col)) node.SolidArgbColor = col.GetUInt32();
        if (el.TryGetProperty("startTimeTicks", out JsonElement st)) node.StartTime = TimeSpan.FromTicks(st.GetInt64());
        if (el.TryGetProperty("durationTicks", out JsonElement dur)) node.Duration = TimeSpan.FromTicks(dur.GetInt64());
        if (el.TryGetProperty("trimStartTicks", out JsonElement trim)) node.TrimStart = TimeSpan.FromTicks(trim.GetInt64());
        if (el.TryGetProperty("fpsNum", out JsonElement fn)) node.SourceFrameRateNumerator = fn.GetUInt32();
        if (el.TryGetProperty("fpsDen", out JsonElement fd)) node.SourceFrameRateDenominator = fd.GetUInt32();
        if (el.TryGetProperty("outOfRangeBehavior", out JsonElement oor))
            node.OutOfRangeBehavior = ReadEnum<MediaVideoOutOfRangeBehavior>(oor, "outOfRangeBehavior");
        return node;
    }

    private static MediaColorGradeNode ReadColorGrade(JsonElement el, string id, string name)
    {
        var node = new MediaColorGradeNode(id, name);
        if (el.TryGetProperty("interpolationMode", out JsonElement im))
            node.InterpolationMode = ReadEnum<ColorLutInterpolationMode>(im, "interpolationMode");
        if (el.TryGetProperty("colorSpaceMode", out JsonElement cs))
            node.ColorSpaceMode = ReadEnum<ColorLutColorSpaceMode>(cs, "colorSpaceMode");
        if (el.TryGetProperty("lutCube", out JsonElement cubeEl) && cubeEl.GetString() is { Length: > 0 } cubeText)
            node.Lut = CubeLutParser.Parse(cubeText);
        ReadFloatTrack(el, "lutIntensity", node.LutIntensityTrack);
        ReadFloatTrack(el, "exposureStops", node.ExposureStopsTrack);
        ReadFloatTrack(el, "temperature", node.TemperatureTrack);
        ReadFloatTrack(el, "tint", node.TintTrack);
        ReadVector3Track(el, "lift", node.LiftTrack);
        ReadVector3Track(el, "gamma", node.GammaTrack);
        ReadVector3Track(el, "gain", node.GainTrack);
        ReadFloatTrack(el, "brightness", node.BrightnessTrack);
        ReadFloatTrack(el, "contrast", node.ContrastTrack);
        ReadFloatTrack(el, "saturation", node.SaturationTrack);
        ReadFloatTrack(el, "grayscale", node.GrayscaleTrack);
        ReadFloatTrack(el, "sepia", node.SepiaTrack);
        ReadFloatTrack(el, "invert", node.InvertTrack);
        return node;
    }

    private static MediaOpticalFlowRetimeNode ReadOpticalFlow(JsonElement el, string id, string name)
    {
        RetimingCurve curve = el.TryGetProperty("retimingCurve", out JsonElement curveEl)
            ? ReadRetimingCurve(curveEl)
            : new RetimingCurve(1d);
        var node = new MediaOpticalFlowRetimeNode(id, curve, name);
        if (el.TryGetProperty("mode", out JsonElement modeEl))
            node.Mode = ReadEnum<OpticalFlowRetimeMode>(modeEl, "mode");
        if (el.TryGetProperty("quality", out JsonElement q))
        {
            if (q.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("'quality' must be a JSON object.");
            }
            var settings = new OpticalFlowQualitySettings(
                PyramidLevels: q.GetProperty("pyramidLevels").GetInt32(),
                SearchRadius: q.GetProperty("searchRadius").GetInt32(),
                PatchRadius: q.GetProperty("patchRadius").GetInt32(),
                GradientWeight: ReadFiniteSingle(q.GetProperty("gradientWeight"), "gradientWeight"),
                RegularizationWeight: ReadFiniteSingle(q.GetProperty("regularizationWeight"), "regularizationWeight"),
                MaxDisplacementPixels: ReadFiniteSingle(q.GetProperty("maxDisplacementPixels"), "maxDisplacementPixels"),
                SmoothingRadius: q.GetProperty("smoothingRadius").GetInt32(),
                SpatialSigma: ReadFiniteSingle(q.GetProperty("spatialSigma"), "spatialSigma"),
                RangeSigma: ReadFiniteSingle(q.GetProperty("rangeSigma"), "rangeSigma"),
                FlowSigma: ReadFiniteSingle(q.GetProperty("flowSigma"), "flowSigma"),
                OcclusionThreshold: ReadFiniteSingle(q.GetProperty("occlusionThreshold"), "occlusionThreshold"),
                FlowScale: ReadFiniteSingle(q.GetProperty("flowScale"), "flowScale"));
            settings.Validate();
            node.Quality = settings;
        }
        return node;
    }

    private static MediaVectorOverlayNode ReadVectorOverlay(JsonElement el, string id, string name)
    {
        var node = new MediaVectorOverlayNode(id, name);
        if (el.TryGetProperty("elements", out JsonElement elems))
        {
            if (elems.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("'elements' must be an array.");
            }
            foreach (JsonElement item in elems.EnumerateArray())
            {
                node.Elements.Add(ReadVectorElement(item));
            }
        }
        return node;
    }

    private static MediaCompositeNode ReadComposite(JsonElement el, string id, string name)
    {
        var node = new MediaCompositeNode(id, name);
        if (el.TryGetProperty("blendMode", out JsonElement bm))
            node.BlendMode = ReadEnum<MediaComputeBlendMode>(bm, "blendMode");
        ReadVector4Track(el, "destinationRect", node.DestinationRectTrack);
        ReadFloatTrack(el, "opacity", node.OpacityTrack);
        return node;
    }

    private static MediaBlurNode ReadBlur(JsonElement el, string id, string name)
    {
        var node = new MediaBlurNode(id, name);
        if (el.TryGetProperty("kernelType", out JsonElement kt))
            node.KernelType = ReadEnum<MediaBlurKernelType>(kt, "kernelType");
        ReadFloatTrack(el, "sigma", node.SigmaTrack);
        return node;
    }

    private static MediaAudioSourceNode ReadAudioSource(JsonElement el, string id, string name)
    {
        var node = new MediaAudioSourceNode(id, name);
        if (el.TryGetProperty("sourceKey", out JsonElement sk)) node.SourceKey = sk.GetString();
        if (el.TryGetProperty("sourceUri", out JsonElement su) &&
            Uri.TryCreate(su.GetString(), UriKind.Absolute, out Uri? uri))
        {
            node.SourceUri = uri;
        }
        if (el.TryGetProperty("delayTicks", out JsonElement dl)) node.Delay = TimeSpan.FromTicks(dl.GetInt64());
        if (el.TryGetProperty("trimStartTicks", out JsonElement ts)) node.TrimStart = TimeSpan.FromTicks(ts.GetInt64());
        if (el.TryGetProperty("durationTicks", out JsonElement dur)) node.Duration = TimeSpan.FromTicks(dur.GetInt64());
        if (el.TryGetProperty("preservePitch", out JsonElement pp)) node.PreservePitch = pp.GetBoolean();
        if (el.TryGetProperty("retimingCurve", out JsonElement rc)) node.RetimingCurve = ReadRetimingCurve(rc);
        ReadFloatTrack(el, "gain", node.GainTrack);
        ReadFloatTrack(el, "balance", node.BalanceTrack);
        return node;
    }

    private static MediaAudioMixNode ReadAudioMix(JsonElement el, string id, string name)
    {
        var node = new MediaAudioMixNode(id, name);
        if (el.TryGetProperty("fadeInTicks", out JsonElement fi)) node.FadeInDuration = TimeSpan.FromTicks(fi.GetInt64());
        if (el.TryGetProperty("fadeOutTicks", out JsonElement fo)) node.FadeOutDuration = TimeSpan.FromTicks(fo.GetInt64());
        if (el.TryGetProperty("totalDurationTicks", out JsonElement td)) node.TotalDuration = TimeSpan.FromTicks(td.GetInt64());
        ReadFloatTrack(el, "masterGain", node.MasterGainTrack);
        ReadFloatTrack(el, "masterBalance", node.MasterBalanceTrack);
        return node;
    }

    private static MediaTimelineOutputNode ReadTimelineOutput(JsonElement el, string id, string name)
    {
        var node = new MediaTimelineOutputNode(id, name);
        if (el.TryGetProperty("width", out JsonElement w)) node.Width = w.GetUInt32();
        if (el.TryGetProperty("height", out JsonElement h)) node.Height = h.GetUInt32();
        if (el.TryGetProperty("fpsNum", out JsonElement fn)) node.FrameRateNumerator = fn.GetUInt32();
        if (el.TryGetProperty("fpsDen", out JsonElement fd)) node.FrameRateDenominator = fd.GetUInt32();
        if (el.TryGetProperty("durationTicks", out JsonElement dur)) node.Duration = TimeSpan.FromTicks(dur.GetInt64());
        return node;
    }

    private static void WriteVectorElement(Utf8JsonWriter writer, KeyframedVectorOverlayElement element)
    {
        writer.WriteStartObject();
        writer.WriteString("id", element.Id);
        writer.WriteString("name", element.Name);
        writer.WriteBoolean("isVisible", element.IsVisible);
        writer.WriteNumber("zOrder", element.ZOrder);
        writer.WriteNumber("coordinateSpace", (int)element.CoordinateSpace);
        writer.WriteNumber("blendMode", (int)element.BlendMode);
        writer.WriteNumber("startTimeTicks", element.StartTime.Ticks);
        writer.WriteNumber("durationTicks", element.Duration.Ticks);

        writer.WritePropertyName("geometry");
        WritePathGeometry(writer, element.Geometry);

        if (element.FillBrush is { } fill)
        {
            writer.WritePropertyName("fillBrush");
            WriteBrush(writer, fill);
        }
        if (element.StrokePen is { } pen)
        {
            writer.WritePropertyName("strokePen");
            WritePen(writer, pen);
        }

        WriteVector2Track(writer, "position", element.PositionTrack);
        WriteVector2Track(writer, "anchor", element.AnchorTrack);
        WriteVector2Track(writer, "scale", element.ScaleTrack);
        WriteFloatTrack(writer, "rotationDegrees", element.RotationDegreesTrack);
        WriteFloatTrack(writer, "opacity", element.OpacityTrack);
        WriteVector4Track(writer, "fillTint", element.FillTintTrack);
        WriteFloatTrack(writer, "strokeThickness", element.StrokeThicknessTrack);
        WriteFloatTrack(writer, "trimStart", element.TrimStartTrack);
        WriteFloatTrack(writer, "trimEnd", element.TrimEndTrack);
        writer.WriteEndObject();
    }

    private static KeyframedVectorOverlayElement ReadVectorElement(JsonElement el)
    {
        string id = ReadRequiredString(el, "id");
        PathGeometry geom = ReadPathGeometry(el.GetProperty("geometry"));
        Brush? fill = el.TryGetProperty("fillBrush", out JsonElement fillEl) ? ReadBrush(fillEl) : null;
        Pen? pen = el.TryGetProperty("strokePen", out JsonElement penEl) ? ReadPen(penEl) : null;

        var element = new KeyframedVectorOverlayElement(id, geom, fill, pen)
        {
            Name = el.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? id : id,
            IsVisible = !el.TryGetProperty("isVisible", out JsonElement v) || v.GetBoolean(),
            ZOrder = el.TryGetProperty("zOrder", out JsonElement z) ? z.GetInt32() : 0,
            CoordinateSpace = el.TryGetProperty("coordinateSpace", out JsonElement cs)
                ? ReadEnum<VectorOverlayCoordinateSpace>(cs, "coordinateSpace")
                : VectorOverlayCoordinateSpace.Pixels,
            BlendMode = el.TryGetProperty("blendMode", out JsonElement bm)
                ? ReadEnum<MediaComputeBlendMode>(bm, "blendMode")
                : MediaComputeBlendMode.SrcOver,
            StartTime = el.TryGetProperty("startTimeTicks", out JsonElement st)
                ? TimeSpan.FromTicks(st.GetInt64())
                : TimeSpan.Zero,
            Duration = el.TryGetProperty("durationTicks", out JsonElement dur)
                ? TimeSpan.FromTicks(dur.GetInt64())
                : TimeSpan.MaxValue
        };

        ReadVector2Track(el, "position", element.PositionTrack);
        ReadVector2Track(el, "anchor", element.AnchorTrack);
        ReadVector2Track(el, "scale", element.ScaleTrack);
        ReadFloatTrack(el, "rotationDegrees", element.RotationDegreesTrack);
        ReadFloatTrack(el, "opacity", element.OpacityTrack);
        ReadVector4Track(el, "fillTint", element.FillTintTrack);
        ReadFloatTrack(el, "strokeThickness", element.StrokeThicknessTrack);
        ReadFloatTrack(el, "trimStart", element.TrimStartTrack);
        ReadFloatTrack(el, "trimEnd", element.TrimEndTrack);
        return element;
    }

    private static void WritePathGeometry(Utf8JsonWriter writer, PathGeometry path)
    {
        writer.WriteStartObject();
        writer.WriteNumber("fillRule", (int)path.FillRule);
        if (path.IsCombined &&
            path.PathA is { } opA &&
            path.PathB is { } opB)
        {
            writer.WriteBoolean("isCombined", true);
            writer.WriteNumber("booleanOperation", path.Op);
            writer.WritePropertyName("operandA");
            WritePathGeometry(writer, opA);
            writer.WritePropertyName("operandB");
            WritePathGeometry(writer, opB);
            writer.WriteEndObject();
            return;
        }

        writer.WriteStartArray("figures");
        foreach (PathFigure fig in path.Figures)
        {
            writer.WriteStartObject();
            WriteVec2(writer, "start", fig.StartPoint);
            writer.WriteBoolean("isClosed", fig.IsClosed);
            writer.WriteBoolean("isFilled", fig.IsFilled);
            writer.WriteStartArray("segments");
            foreach (PathSegment seg in fig.Segments)
            {
                writer.WriteStartObject();
                writer.WriteBoolean("isSmoothJoin", seg.IsSmoothJoin);
                writer.WriteBoolean("isStroked", seg.IsStroked);
                switch (seg)
                {
                    case LineSegment line:
                        writer.WriteString("type", "L");
                        WriteVec2(writer, "p", line.Point);
                        break;
                    case QuadraticBezierSegment q:
                        writer.WriteString("type", "Q");
                        WriteVec2(writer, "c", q.ControlPoint);
                        WriteVec2(writer, "p", q.Point);
                        break;
                    case CubicBezierSegment c:
                        writer.WriteString("type", "C");
                        WriteVec2(writer, "c1", c.ControlPoint1);
                        WriteVec2(writer, "c2", c.ControlPoint2);
                        WriteVec2(writer, "p", c.Point);
                        break;
                    case RationalQuadraticBezierSegment rq:
                        writer.WriteString("type", "RQ");
                        WriteVec2(writer, "c", rq.ControlPoint);
                        WriteVec2(writer, "p", rq.Point);
                        writer.WriteNumber("w", rq.Weight);
                        break;
                    case RationalCubicBezierSegment rc:
                        writer.WriteString("type", "RC");
                        WriteVec2(writer, "c1", rc.ControlPoint1);
                        WriteVec2(writer, "c2", rc.ControlPoint2);
                        WriteVec2(writer, "p", rc.Point);
                        writer.WriteNumber("w1", rc.Weight1);
                        writer.WriteNumber("w2", rc.Weight2);
                        break;
                    case ArcSegment a:
                        writer.WriteString("type", "A");
                        WriteVec2(writer, "p", a.Point);
                        WriteVec2(writer, "size", a.Size);
                        writer.WriteNumber("rot", a.RotationAngle);
                        writer.WriteBoolean("large", a.IsLargeArc);
                        writer.WriteNumber("sweep", (int)a.SweepDirection);
                        break;
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static PathGeometry ReadPathGeometry(JsonElement el)
    {
        var fillRule = ReadEnum<FillRule>(el.GetProperty("fillRule"), "fillRule");
        if (el.TryGetProperty("isCombined", out JsonElement comb) && comb.GetBoolean())
        {
            PathGeometry a = ReadPathGeometry(el.GetProperty("operandA"));
            PathGeometry b = ReadPathGeometry(el.GetProperty("operandB"));
            var op = ReadEnum<PathBooleanOperation>(el.GetProperty("booleanOperation"), "booleanOperation");
            PathGeometry combined = PathGeometry.CombineDeferred(a, b, op);
            combined.FillRule = fillRule;
            return combined;
        }

        var path = new PathGeometry { FillRule = fillRule };
        JsonElement figuresEl = el.GetProperty("figures");
        if (figuresEl.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("'figures' must be an array.");
        }
        foreach (JsonElement figEl in figuresEl.EnumerateArray())
        {
            var fig = new PathFigure(
                ReadVec2(figEl.GetProperty("start")),
                figEl.GetProperty("isClosed").GetBoolean())
            {
                IsFilled = figEl.GetProperty("isFilled").GetBoolean()
            };
            JsonElement segsEl = figEl.GetProperty("segments");
            if (segsEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("'segments' must be an array.");
            }
            foreach (JsonElement segEl in segsEl.EnumerateArray())
            {
                bool smooth = segEl.GetProperty("isSmoothJoin").GetBoolean();
                bool stroked = segEl.GetProperty("isStroked").GetBoolean();
                string type = ReadRequiredString(segEl, "type");
                PathSegment seg = type switch
                {
                    "L" => new LineSegment(ReadVec2(segEl.GetProperty("p")), smooth, stroked),
                    "Q" => new QuadraticBezierSegment(ReadVec2(segEl.GetProperty("c")), ReadVec2(segEl.GetProperty("p")), smooth, stroked),
                    "C" => new CubicBezierSegment(ReadVec2(segEl.GetProperty("c1")), ReadVec2(segEl.GetProperty("c2")), ReadVec2(segEl.GetProperty("p")), smooth, stroked),
                    "RQ" => new RationalQuadraticBezierSegment(ReadVec2(segEl.GetProperty("c")), ReadVec2(segEl.GetProperty("p")), ReadFiniteSingle(segEl.GetProperty("w"), "w"), smooth, stroked),
                    "RC" => new RationalCubicBezierSegment(ReadVec2(segEl.GetProperty("c1")), ReadVec2(segEl.GetProperty("c2")), ReadVec2(segEl.GetProperty("p")), ReadFiniteSingle(segEl.GetProperty("w1"), "w1"), ReadFiniteSingle(segEl.GetProperty("w2"), "w2"), smooth, stroked),
                    "A" => new ArcSegment(ReadVec2(segEl.GetProperty("p")), ReadVec2(segEl.GetProperty("size")), ReadFiniteSingle(segEl.GetProperty("rot"), "rot"), segEl.GetProperty("large").GetBoolean(), ReadEnum<SweepDirection>(segEl.GetProperty("sweep"), "sweep"), smooth, stroked),
                    _ => throw new InvalidDataException($"Unknown PathSegment type '{type}'.")
                };
                fig.Segments.Add(seg);
            }
            path.Figures.Add(fig);
        }
        return path;
    }

    private static void WriteBrush(Utf8JsonWriter writer, Brush brush)
    {
        writer.WriteStartObject();
        writer.WriteNumber("opacity", brush.Opacity);
        switch (brush)
        {
            case SolidColorBrush solid:
                writer.WriteString("kind", "Solid");
                WriteVec4(writer, "color", solid.Color);
                break;

            case LinearGradientBrush linear:
                writer.WriteString("kind", "LinearGradient");
                WriteVec2(writer, "startPoint", linear.StartPoint);
                WriteVec2(writer, "endPoint", linear.EndPoint);
                writer.WriteNumber("spreadMethod", (int)linear.SpreadMethod);
                writer.WriteNumber("colorInterpolation", (int)linear.ColorInterpolationMode);
                if (linear.CoordinateTransform != Matrix4x4.Identity)
                {
                    WriteAffineTransform2D(writer, "coordinateTransform", linear.CoordinateTransform);
                }
                WriteStops(writer, linear.Stops);
                break;

            case RadialGradientBrush radial:
                writer.WriteString("kind", "RadialGradient");
                WriteVec2(writer, "center", radial.Center);
                WriteVec2(writer, "origin", radial.GradientOrigin);
                writer.WriteNumber("radiusX", radial.RadiusX);
                writer.WriteNumber("radiusY", radial.RadiusY);
                writer.WriteNumber("spreadMethod", (int)radial.SpreadMethod);
                writer.WriteNumber("colorInterpolation", (int)radial.ColorInterpolationMode);
                if (radial.CoordinateTransform != Matrix4x4.Identity)
                {
                    WriteAffineTransform2D(writer, "coordinateTransform", radial.CoordinateTransform);
                }
                WriteStops(writer, radial.Stops);
                break;

            default:
                throw new NotSupportedException($"Brush type '{brush.GetType().Name}' is not supported by compute graph serialization.");
        }
        writer.WriteEndObject();
    }

    private static Brush ReadBrush(JsonElement el)
    {
        string kind = ReadRequiredString(el, "kind");
        float opacity = el.TryGetProperty("opacity", out JsonElement opEl) ? ReadFiniteSingle(opEl, "opacity") : 1f;
        return kind switch
        {
            "Solid" => new SolidColorBrush(ReadVec4(el.GetProperty("color"))) { Opacity = opacity },
            "LinearGradient" => new LinearGradientBrush(
                ReadVec2(el.GetProperty("startPoint")),
                ReadVec2(el.GetProperty("endPoint")),
                ReadStops(el.GetProperty("stops")))
            {
                Opacity = opacity,
                SpreadMethod = ReadEnum<GradientSpreadMethod>(el.GetProperty("spreadMethod"), "spreadMethod"),
                ColorInterpolationMode = ReadEnum<GradientColorInterpolationMode>(el.GetProperty("colorInterpolation"), "colorInterpolation"),
                CoordinateTransform = el.TryGetProperty("coordinateTransform", out JsonElement lct)
                    ? ReadAffineTransform2D(lct)
                    : Matrix4x4.Identity
            },
            "RadialGradient" => new RadialGradientBrush(
                ReadVec2(el.GetProperty("center")),
                ReadVec2(el.GetProperty("origin")),
                ReadFiniteSingle(el.GetProperty("radiusX"), "radiusX"),
                ReadFiniteSingle(el.GetProperty("radiusY"), "radiusY"),
                ReadStops(el.GetProperty("stops")))
            {
                Opacity = opacity,
                SpreadMethod = ReadEnum<GradientSpreadMethod>(el.GetProperty("spreadMethod"), "spreadMethod"),
                ColorInterpolationMode = ReadEnum<GradientColorInterpolationMode>(el.GetProperty("colorInterpolation"), "colorInterpolation"),
                CoordinateTransform = el.TryGetProperty("coordinateTransform", out JsonElement rct)
                    ? ReadAffineTransform2D(rct)
                    : Matrix4x4.Identity
            },
            _ => throw new InvalidDataException($"Unknown Brush kind '{kind}'.")
        };
    }

    private static void WritePen(Utf8JsonWriter writer, Pen pen)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("brush");
        WriteBrush(writer, pen.Brush);
        writer.WriteNumber("thickness", pen.Thickness);
        writer.WriteNumber("lineJoin", (int)pen.LineJoin);
        writer.WriteNumber("miterLimit", pen.MiterLimit);
        writer.WriteNumber("startCap", (int)pen.StartLineCap);
        writer.WriteNumber("endCap", (int)pen.EndLineCap);
        writer.WriteNumber("dashCap", (int)pen.DashCap);
        writer.WriteNumber("dashOffset", pen.DashOffset);
        writer.WriteNumber("strokeTransformMode", (int)pen.StrokeTransformMode);
        writer.WriteBoolean("clipMiterAtLimit", pen.ClipMiterAtLimit);
        writer.WriteBoolean("useWpfJoinSemantics", pen.UseWpfJoinSemantics);
        if (pen.DashArray is { Length: > 0 } dashes)
        {
            writer.WriteStartArray("dashArray");
            for (int i = 0; i < dashes.Length; i++) writer.WriteNumberValue(dashes[i]);
            writer.WriteEndArray();
        }
        writer.WriteEndObject();
    }

    private static Pen ReadPen(JsonElement el)
    {
        Brush brush = ReadBrush(el.GetProperty("brush"));
        double[]? dashes = null;
        if (el.TryGetProperty("dashArray", out JsonElement da))
        {
            if (da.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("'dashArray' must be an array.");
            }
            var list = new List<double>();
            foreach (JsonElement item in da.EnumerateArray()) list.Add(ReadFiniteDouble(item, "dashArray"));
            dashes = list.ToArray();
        }
        PenStrokeTransformMode transformMode = el.TryGetProperty("strokeTransformMode", out JsonElement stm)
            ? ReadEnum<PenStrokeTransformMode>(stm, "strokeTransformMode")
            : PenStrokeTransformMode.Normal;
        return new Pen(
            brush,
            ReadFiniteSingle(el.GetProperty("thickness"), "thickness"),
            ReadEnum<PenLineJoin>(el.GetProperty("lineJoin"), "lineJoin"),
            ReadFiniteSingle(el.GetProperty("miterLimit"), "miterLimit"),
            ReadEnum<PenLineCap>(el.GetProperty("startCap"), "startCap"),
            ReadEnum<PenLineCap>(el.GetProperty("endCap"), "endCap"),
            ReadEnum<PenLineCap>(el.GetProperty("dashCap"), "dashCap"),
            dashes,
            ReadFiniteDouble(el.GetProperty("dashOffset"), "dashOffset"),
            transformMode)
        {
            ClipMiterAtLimit = el.TryGetProperty("clipMiterAtLimit", out JsonElement cm) && cm.GetBoolean(),
            UseWpfJoinSemantics = el.TryGetProperty("useWpfJoinSemantics", out JsonElement wpf) && wpf.GetBoolean()
        };
    }

    private static void WriteStops(Utf8JsonWriter writer, GradientStop[]? stops)
    {
        writer.WriteStartArray("stops");
        if (stops is not null)
        {
            for (int i = 0; i < stops.Length; i++)
            {
                writer.WriteStartObject();
                WriteVec4(writer, "color", stops[i].Color);
                writer.WriteNumber("offset", stops[i].Offset);
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();
    }

    private static GradientStop[] ReadStops(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("'stops' must be an array.");
        }
        var list = new List<GradientStop>();
        foreach (JsonElement item in el.EnumerateArray())
        {
            list.Add(new GradientStop(ReadVec4(item.GetProperty("color")), ReadFiniteSingle(item.GetProperty("offset"), "offset")));
        }
        return list.ToArray();
    }

    private static void WriteRetimingCurve(Utf8JsonWriter writer, string name, RetimingCurve curve)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("mode", (int)curve.Mode);
        writer.WriteNumber("sourceStartOffsetTicks", curve.SourceStartOffset.Ticks);
        WriteDoubleTrack(writer, "speedTrack", curve.SpeedTrack);
        WriteDoubleTrack(writer, "sourceTimeSecondsTrack", curve.SourceTimeSecondsTrack);
        writer.WriteEndObject();
    }

    private static RetimingCurve ReadRetimingCurve(JsonElement el)
    {
        var mode = ReadEnum<RetimingCurveMode>(el.GetProperty("mode"), "mode");
        var curve = new RetimingCurve(1d, mode)
        {
            SourceStartOffset = TimeSpan.FromTicks(el.GetProperty("sourceStartOffsetTicks").GetInt64())
        };
        ReadDoubleTrack(el, "speedTrack", curve.SpeedTrack);
        ReadDoubleTrack(el, "sourceTimeSecondsTrack", curve.SourceTimeSecondsTrack);
        return curve;
    }

    private static void WriteFloatTrack(Utf8JsonWriter writer, string name, KeyframeTrack<float> track)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("default", track.DefaultValue);
        writer.WriteStartArray("keys");
        foreach (Keyframe<float> k in track.Keyframes)
        {
            WriteKeyframeEnvelope(writer, k.Time, k.Interpolation, k.ControlPoint1, k.ControlPoint2, () => writer.WriteNumber("v", k.Value));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void ReadFloatTrack(JsonElement owner, string name, KeyframeTrack<float> target)
    {
        if (!owner.TryGetProperty(name, out JsonElement el)) return;
        target.DefaultValue = ReadFiniteSingle(el.GetProperty("default"), name);
        target.Clear();
        foreach (JsonElement k in el.GetProperty("keys").EnumerateArray())
        {
            ReadKeyframeEnvelope(k, out TimeSpan time, out KeyframeInterpolation interp, out Vector2 cp1, out Vector2 cp2);
            target.SetKeyframe(time, ReadFiniteSingle(k.GetProperty("v"), name), interp, cp1, cp2);
        }
    }

    private static void WriteDoubleTrack(Utf8JsonWriter writer, string name, KeyframeTrack<double> track)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("default", track.DefaultValue);
        writer.WriteStartArray("keys");
        foreach (Keyframe<double> k in track.Keyframes)
        {
            WriteKeyframeEnvelope(writer, k.Time, k.Interpolation, k.ControlPoint1, k.ControlPoint2, () => writer.WriteNumber("v", k.Value));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void ReadDoubleTrack(JsonElement owner, string name, KeyframeTrack<double> target)
    {
        if (!owner.TryGetProperty(name, out JsonElement el)) return;
        target.DefaultValue = ReadFiniteDouble(el.GetProperty("default"), name);
        target.Clear();
        foreach (JsonElement k in el.GetProperty("keys").EnumerateArray())
        {
            ReadKeyframeEnvelope(k, out TimeSpan time, out KeyframeInterpolation interp, out Vector2 cp1, out Vector2 cp2);
            target.SetKeyframe(time, ReadFiniteDouble(k.GetProperty("v"), name), interp, cp1, cp2);
        }
    }

    private static void WriteVector2Track(Utf8JsonWriter writer, string name, KeyframeTrack<Vector2> track)
    {
        writer.WriteStartObject(name);
        WriteVec2(writer, "default", track.DefaultValue);
        writer.WriteStartArray("keys");
        foreach (Keyframe<Vector2> k in track.Keyframes)
        {
            WriteKeyframeEnvelope(writer, k.Time, k.Interpolation, k.ControlPoint1, k.ControlPoint2, () => WriteVec2(writer, "v", k.Value));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void ReadVector2Track(JsonElement owner, string name, KeyframeTrack<Vector2> target)
    {
        if (!owner.TryGetProperty(name, out JsonElement el)) return;
        target.DefaultValue = ReadVec2(el.GetProperty("default"));
        target.Clear();
        foreach (JsonElement k in el.GetProperty("keys").EnumerateArray())
        {
            ReadKeyframeEnvelope(k, out TimeSpan time, out KeyframeInterpolation interp, out Vector2 cp1, out Vector2 cp2);
            target.SetKeyframe(time, ReadVec2(k.GetProperty("v")), interp, cp1, cp2);
        }
    }

    private static void WriteVector3Track(Utf8JsonWriter writer, string name, KeyframeTrack<Vector3> track)
    {
        writer.WriteStartObject(name);
        WriteVec3(writer, "default", track.DefaultValue);
        writer.WriteStartArray("keys");
        foreach (Keyframe<Vector3> k in track.Keyframes)
        {
            WriteKeyframeEnvelope(writer, k.Time, k.Interpolation, k.ControlPoint1, k.ControlPoint2, () => WriteVec3(writer, "v", k.Value));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void ReadVector3Track(JsonElement owner, string name, KeyframeTrack<Vector3> target)
    {
        if (!owner.TryGetProperty(name, out JsonElement el)) return;
        target.DefaultValue = ReadVec3(el.GetProperty("default"));
        target.Clear();
        foreach (JsonElement k in el.GetProperty("keys").EnumerateArray())
        {
            ReadKeyframeEnvelope(k, out TimeSpan time, out KeyframeInterpolation interp, out Vector2 cp1, out Vector2 cp2);
            target.SetKeyframe(time, ReadVec3(k.GetProperty("v")), interp, cp1, cp2);
        }
    }

    private static void WriteVector4Track(Utf8JsonWriter writer, string name, KeyframeTrack<Vector4> track)
    {
        writer.WriteStartObject(name);
        WriteVec4(writer, "default", track.DefaultValue);
        writer.WriteStartArray("keys");
        foreach (Keyframe<Vector4> k in track.Keyframes)
        {
            WriteKeyframeEnvelope(writer, k.Time, k.Interpolation, k.ControlPoint1, k.ControlPoint2, () => WriteVec4(writer, "v", k.Value));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void ReadVector4Track(JsonElement owner, string name, KeyframeTrack<Vector4> target)
    {
        if (!owner.TryGetProperty(name, out JsonElement el)) return;
        target.DefaultValue = ReadVec4(el.GetProperty("default"));
        target.Clear();
        foreach (JsonElement k in el.GetProperty("keys").EnumerateArray())
        {
            ReadKeyframeEnvelope(k, out TimeSpan time, out KeyframeInterpolation interp, out Vector2 cp1, out Vector2 cp2);
            target.SetKeyframe(time, ReadVec4(k.GetProperty("v")), interp, cp1, cp2);
        }
    }

    private static void WriteKeyframeEnvelope(
        Utf8JsonWriter writer,
        TimeSpan time,
        KeyframeInterpolation interpolation,
        Vector2 cp1,
        Vector2 cp2,
        Action writeValue)
    {
        writer.WriteStartObject();
        writer.WriteNumber("t", time.Ticks);
        writer.WriteNumber("i", (int)interpolation);
        if (interpolation == KeyframeInterpolation.CubicBezier)
        {
            WriteVec2(writer, "cp1", cp1);
            WriteVec2(writer, "cp2", cp2);
        }
        writeValue();
        writer.WriteEndObject();
    }

    private static void ReadKeyframeEnvelope(
        JsonElement el,
        out TimeSpan time,
        out KeyframeInterpolation interpolation,
        out Vector2 cp1,
        out Vector2 cp2)
    {
        time = TimeSpan.FromTicks(el.GetProperty("t").GetInt64());
        interpolation = ReadEnum<KeyframeInterpolation>(el.GetProperty("i"), "i");
        cp1 = el.TryGetProperty("cp1", out JsonElement c1) ? ReadVec2(c1) : new Vector2(0.42f, 0f);
        cp2 = el.TryGetProperty("cp2", out JsonElement c2) ? ReadVec2(c2) : new Vector2(0.58f, 1f);
    }

    private static void WriteAffineTransform2D(Utf8JsonWriter writer, string name, Matrix4x4 m)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(m.M11);
        writer.WriteNumberValue(m.M12);
        writer.WriteNumberValue(m.M21);
        writer.WriteNumberValue(m.M22);
        writer.WriteNumberValue(m.M41);
        writer.WriteNumberValue(m.M42);
        writer.WriteEndArray();
    }

    private static Matrix4x4 ReadAffineTransform2D(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 6)
        {
            throw new InvalidDataException("Expected a 6-element affine transform array.");
        }
        Matrix4x4 m = Matrix4x4.Identity;
        m.M11 = ReadFiniteSingle(el[0], "coordinateTransform[0]");
        m.M12 = ReadFiniteSingle(el[1], "coordinateTransform[1]");
        m.M21 = ReadFiniteSingle(el[2], "coordinateTransform[2]");
        m.M22 = ReadFiniteSingle(el[3], "coordinateTransform[3]");
        m.M41 = ReadFiniteSingle(el[4], "coordinateTransform[4]");
        m.M42 = ReadFiniteSingle(el[5], "coordinateTransform[5]");
        return m;
    }

    private static void WriteVec2(Utf8JsonWriter writer, string name, Vector2 v)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(v.X);
        writer.WriteNumberValue(v.Y);
        writer.WriteEndArray();
    }

    private static Vector2 ReadVec2(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 2)
        {
            throw new InvalidDataException("Expected a 2-element numeric array.");
        }
        return new Vector2(ReadFiniteSingle(el[0], "vec2[0]"), ReadFiniteSingle(el[1], "vec2[1]"));
    }

    private static void WriteVec3(Utf8JsonWriter writer, string name, Vector3 v)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(v.X);
        writer.WriteNumberValue(v.Y);
        writer.WriteNumberValue(v.Z);
        writer.WriteEndArray();
    }

    private static Vector3 ReadVec3(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 3)
        {
            throw new InvalidDataException("Expected a 3-element numeric array.");
        }
        return new Vector3(
            ReadFiniteSingle(el[0], "vec3[0]"),
            ReadFiniteSingle(el[1], "vec3[1]"),
            ReadFiniteSingle(el[2], "vec3[2]"));
    }

    private static void WriteVec4(Utf8JsonWriter writer, string name, Vector4 v)
    {
        writer.WriteStartArray(name);
        writer.WriteNumberValue(v.X);
        writer.WriteNumberValue(v.Y);
        writer.WriteNumberValue(v.Z);
        writer.WriteNumberValue(v.W);
        writer.WriteEndArray();
    }

    private static Vector4 ReadVec4(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 4)
        {
            throw new InvalidDataException("Expected a 4-element numeric array.");
        }
        return new Vector4(
            ReadFiniteSingle(el[0], "vec4[0]"),
            ReadFiniteSingle(el[1], "vec4[1]"),
            ReadFiniteSingle(el[2], "vec4[2]"),
            ReadFiniteSingle(el[3], "vec4[3]"));
    }

    private static TEnum ReadEnum<TEnum>(JsonElement el, string name)
        where TEnum : struct, Enum
    {
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int raw))
        {
            throw new InvalidDataException($"Enum property '{name}' must be an integer.");
        }
        TEnum value = (TEnum)Enum.ToObject(typeof(TEnum), raw);
        if (!Enum.IsDefined(value))
        {
            throw new InvalidDataException($"Undefined enum value {raw} for '{name}' ({typeof(TEnum).Name}).");
        }
        return value;
    }

    private static float ReadFiniteSingle(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetSingle(out float value) || !float.IsFinite(value))
        {
            throw new InvalidDataException($"Property '{name}' must be a finite single-precision number.");
        }
        return value;
    }

    private static double ReadFiniteDouble(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Number || !el.TryGetDouble(out double value) || !double.IsFinite(value))
        {
            throw new InvalidDataException($"Property '{name}' must be a finite double-precision number.");
        }
        return value;
    }

    private static string ReadRequiredString(JsonElement el, string name) =>
        el.GetProperty(name).GetString() ??
        throw new InvalidDataException($"Required string property '{name}' cannot be null.");
}
