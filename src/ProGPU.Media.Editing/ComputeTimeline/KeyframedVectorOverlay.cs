using System.Numerics;
using ProGPU.Vector;

namespace ProGPU.Media.Editing;

/// <summary>
/// Coordinate space used by <see cref="KeyframedVectorOverlayElement"/> position
/// keyframes.
/// </summary>
public enum VectorOverlayCoordinateSpace
{
    /// <summary>Position keyframes are specified in destination pixel coordinates.</summary>
    Pixels = 0,

    /// <summary>Position keyframes are normalized in [0, 1] relative to the output frame size.</summary>
    Normalized = 1
}

/// <summary>
/// GPU blend modes supported across compute timeline compositing and vector overlay nodes.
/// </summary>
public enum MediaComputeBlendMode
{
    SrcOver = 0,
    Multiply = 1,
    Screen = 2,
    Overlay = 3,
    Add = 4,
    Darken = 5,
    Lighten = 6,
    Difference = 7,
    SoftLight = 8,
    HardLight = 9
}

/// <summary>
/// Evaluated per-frame transform and style state of one <see cref="KeyframedVectorOverlayElement"/>.
/// </summary>
public readonly record struct VectorOverlayFrameState(
    bool IsActive,
    Vector2 PositionPixels,
    Vector2 Anchor,
    Vector2 Scale,
    float RotationDegrees,
    float Opacity,
    Vector4 FillTint,
    float StrokeThickness,
    float TrimStart,
    float TrimEnd);

/// <summary>
/// One keyframed vector motion-graphics element rendered by <see cref="MediaVectorOverlayNode"/>.
/// Directly shares <see cref="ProGPU.Vector.PathGeometry"/>, <see cref="ProGPU.Vector.Brush"/>,
/// and <see cref="ProGPU.Vector.Pen"/> with the core ProGPU vector rasterization pipeline.
/// </summary>
public sealed class KeyframedVectorOverlayElement
{
    private TimeSpan _startTime = TimeSpan.Zero;
    private TimeSpan _duration = TimeSpan.MaxValue;
    private PathGeometry _geometry;

    public KeyframedVectorOverlayElement(
        string id,
        PathGeometry geometry,
        Brush? fillBrush = null,
        Pen? strokePen = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(geometry);

        Id = id;
        Name = id;
        _geometry = geometry;
        FillBrush = fillBrush;
        StrokePen = strokePen;
    }

    public string Id { get; }

    public string Name { get; set; }

    public bool IsVisible { get; set; } = true;

    public int ZOrder { get; set; }

    public VectorOverlayCoordinateSpace CoordinateSpace { get; set; } =
        VectorOverlayCoordinateSpace.Pixels;

    public MediaComputeBlendMode BlendMode { get; set; } =
        MediaComputeBlendMode.SrcOver;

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
            if (value < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            _duration = value;
        }
    }

    public PathGeometry Geometry
    {
        get => _geometry;
        set => _geometry = value ?? throw new ArgumentNullException(nameof(value));
    }

    public Brush? FillBrush { get; set; }

    public Pen? StrokePen { get; set; }

    /// <summary>Keyframed X/Y translation in <see cref="CoordinateSpace"/> units.</summary>
    public KeyframeTrack<Vector2> PositionTrack { get; } = new(Vector2.Zero);

    /// <summary>Keyframed local transform pivot / anchor point in path coordinates.</summary>
    public KeyframeTrack<Vector2> AnchorTrack { get; } = new(Vector2.Zero);

    /// <summary>Keyframed non-uniform scale factors.</summary>
    public KeyframeTrack<Vector2> ScaleTrack { get; } = new(Vector2.One);

    /// <summary>Keyframed clockwise rotation in degrees around the anchor point.</summary>
    public KeyframeTrack<float> RotationDegreesTrack { get; } = new(0f);

    /// <summary>Keyframed element opacity clamped to [0, 1].</summary>
    public KeyframeTrack<float> OpacityTrack { get; } = new(1f);

    /// <summary>Keyframed RGBA tint multiplied with the evaluated <see cref="ProGPU.Vector.Brush"/>.</summary>
    public KeyframeTrack<Vector4> FillTintTrack { get; } = new(Vector4.One);

    /// <summary>Keyframed stroke width multiplier (when > 0, overrides <see cref="Pen.Thickness"/> if animated).</summary>
    public KeyframeTrack<float> StrokeThicknessTrack { get; } = new(-1f);

    /// <summary>Keyframed normalized path trim start in [0, 1] for animated stroke/path reveals.</summary>
    public KeyframeTrack<float> TrimStartTrack { get; } = new(0f);

    /// <summary>Keyframed normalized path trim end in [0, 1] for animated stroke/path reveals.</summary>
    public KeyframeTrack<float> TrimEndTrack { get; } = new(1f);

    public bool IsActiveAt(TimeSpan timelinePosition)
    {
        if (!IsVisible || timelinePosition < _startTime)
        {
            return false;
        }
        if (_duration == TimeSpan.MaxValue)
        {
            return true;
        }
        long endTicks = _startTime.Ticks > long.MaxValue - _duration.Ticks
            ? long.MaxValue
            : _startTime.Ticks + _duration.Ticks;
        return timelinePosition.Ticks < endTicks;
    }

    public VectorOverlayFrameState EvaluateAt(
        TimeSpan timelinePosition,
        uint frameWidth,
        uint frameHeight)
    {
        if (!IsActiveAt(timelinePosition))
        {
            return default;
        }

        TimeSpan localTime = timelinePosition - _startTime;
        Vector2 rawPos = PositionTrack.Evaluate(localTime);
        Vector2 positionPixels = CoordinateSpace == VectorOverlayCoordinateSpace.Normalized
            ? new Vector2(rawPos.X * frameWidth, rawPos.Y * frameHeight)
            : rawPos;
        Vector2 anchor = AnchorTrack.Evaluate(localTime);
        Vector2 scale = ScaleTrack.Evaluate(localTime);
        float rotation = RotationDegreesTrack.Evaluate(localTime);
        float opacity = Math.Clamp(OpacityTrack.Evaluate(localTime), 0f, 1f);
        Vector4 tint = Vector4.Clamp(FillTintTrack.Evaluate(localTime), Vector4.Zero, Vector4.One);
        float trackedThickness = StrokeThicknessTrack.Evaluate(localTime);
        float strokeThickness = trackedThickness >= 0f
            ? trackedThickness
            : StrokePen?.Thickness ?? 0f;
        float trimStart = Math.Clamp(TrimStartTrack.Evaluate(localTime), 0f, 1f);
        float trimEnd = Math.Clamp(TrimEndTrack.Evaluate(localTime), 0f, 1f);
        if (trimEnd < trimStart)
        {
            (trimStart, trimEnd) = (trimEnd, trimStart);
        }

        return new VectorOverlayFrameState(
            IsActive: opacity > 0f && MathF.Abs(scale.X) > 1e-5f && MathF.Abs(scale.Y) > 1e-5f,
            PositionPixels: positionPixels,
            Anchor: anchor,
            Scale: scale,
            RotationDegrees: rotation,
            Opacity: opacity,
            FillTint: tint,
            StrokeThickness: strokeThickness,
            TrimStart: trimStart,
            TrimEnd: trimEnd);
    }

    /// <summary>
    /// Computes the 3x2 affine transform mapping path-local coordinates into
    /// destination frame pixels: T(position) * R(rotation) * S(scale) * T(-anchor).
    /// </summary>
    public static Matrix3x2 ComputeLocalToFrameTransform(in VectorOverlayFrameState state)
    {
        float radians = state.RotationDegrees * (MathF.PI / 180f);
        return Matrix3x2.CreateTranslation(-state.Anchor) *
               Matrix3x2.CreateScale(state.Scale) *
               Matrix3x2.CreateRotation(radians) *
               Matrix3x2.CreateTranslation(state.PositionPixels);
    }

    public KeyframedVectorOverlayElement Clone()
    {
        var clone = new KeyframedVectorOverlayElement(
            Id,
            VectorGeometryUtilities.ClonePath(_geometry),
            VectorGeometryUtilities.CloneBrush(FillBrush),
            VectorGeometryUtilities.ClonePen(StrokePen))
        {
            Name = Name,
            IsVisible = IsVisible,
            ZOrder = ZOrder,
            CoordinateSpace = CoordinateSpace,
            BlendMode = BlendMode,
            StartTime = StartTime,
            Duration = Duration
        };
        CopyTrack(PositionTrack, clone.PositionTrack);
        CopyTrack(AnchorTrack, clone.AnchorTrack);
        CopyTrack(ScaleTrack, clone.ScaleTrack);
        CopyTrack(RotationDegreesTrack, clone.RotationDegreesTrack);
        CopyTrack(OpacityTrack, clone.OpacityTrack);
        CopyTrack(FillTintTrack, clone.FillTintTrack);
        CopyTrack(StrokeThicknessTrack, clone.StrokeThicknessTrack);
        CopyTrack(TrimStartTrack, clone.TrimStartTrack);
        CopyTrack(TrimEndTrack, clone.TrimEndTrack);
        return clone;
    }

    private static void CopyTrack<T>(KeyframeTrack<T> source, KeyframeTrack<T> target)
        where T : struct
    {
        target.DefaultValue = source.DefaultValue;
        target.Clear();
        for (int index = 0; index < source.Count; index++)
        {
            target.SetKeyframe(source.Keyframes[index]);
        }
    }
}

/// <summary>
/// Pure geometry utilities over <see cref="ProGPU.Vector.PathGeometry"/>,
/// <see cref="ProGPU.Vector.Brush"/>, and <see cref="ProGPU.Vector.Pen"/> for
/// curve flattening (feeding <see cref="StrokePathGeometry.TryCreateWidenedPath"/>),
/// arc-length path trimming (motion-graphics reveal animations), and deep cloning.
/// </summary>
public static class VectorGeometryUtilities
{
    public const float DefaultFlattenTolerance = 0.25f;

    public static PathGeometry ClonePath(PathGeometry source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.IsCombined &&
            source.PathA is { } opA &&
            source.PathB is { } opB)
        {
            PathGeometry combined = PathGeometry.CombineDeferred(
                ClonePath(opA),
                ClonePath(opB),
                (PathBooleanOperation)source.Op);
            combined.FillRule = source.FillRule;
            return combined;
        }

        var clone = new PathGeometry { FillRule = source.FillRule };
        foreach (PathFigure figure in source.Figures)
        {
            var figClone = new PathFigure(figure.StartPoint, figure.IsClosed)
            {
                IsFilled = figure.IsFilled
            };
            foreach (PathSegment segment in figure.Segments)
            {
                figClone.Segments.Add(CloneSegment(segment));
            }
            clone.Figures.Add(figClone);
        }
        return clone;
    }

    public static Brush? CloneBrush(Brush? brush)
    {
        return brush switch
        {
            null => null,
            SolidColorBrush solid => new SolidColorBrush(solid.Color) { Opacity = solid.Opacity },
            LinearGradientBrush linear => new LinearGradientBrush(
                linear.StartPoint,
                linear.EndPoint,
                linear.Stops is null ? [] : (GradientStop[])linear.Stops.Clone())
            {
                CoordinateTransform = linear.CoordinateTransform,
                SpreadMethod = linear.SpreadMethod,
                ColorInterpolationMode = linear.ColorInterpolationMode,
                Opacity = linear.Opacity
            },
            RadialGradientBrush radial => new RadialGradientBrush(
                radial.Center,
                radial.GradientOrigin,
                radial.RadiusX,
                radial.RadiusY,
                radial.Stops is null ? [] : (GradientStop[])radial.Stops.Clone())
            {
                CoordinateTransform = radial.CoordinateTransform,
                SpreadMethod = radial.SpreadMethod,
                ColorInterpolationMode = radial.ColorInterpolationMode,
                Opacity = radial.Opacity
            },
            _ => brush
        };
    }

    public static Pen? ClonePen(Pen? pen)
    {
        if (pen is null)
        {
            return null;
        }
        Brush brushClone = CloneBrush(pen.Brush) ?? new SolidColorBrush(Vector4.One);
        return new Pen(
            brushClone,
            pen.Thickness,
            pen.LineJoin,
            pen.MiterLimit,
            pen.StartLineCap,
            pen.EndLineCap,
            pen.DashCap,
            pen.DashArray,
            pen.DashOffset,
            pen.StrokeTransformMode)
        {
            ClipMiterAtLimit = pen.ClipMiterAtLimit,
            UseWpfJoinSemantics = pen.UseWpfJoinSemantics
        };
    }

    /// <summary>
    /// Flattens quadratic, cubic, and arc segments into line-only figures suitable
    /// for <see cref="StrokePathGeometry.TryCreateWidenedPath"/> and arc-length trimming.
    /// </summary>
    public static PathGeometry FlattenToLines(
        PathGeometry source,
        float flatnessTolerance = DefaultFlattenTolerance)
    {
        ArgumentNullException.ThrowIfNull(source);
        float tol = float.IsFinite(flatnessTolerance) && flatnessTolerance > 1e-4f
            ? flatnessTolerance
            : DefaultFlattenTolerance;

        var result = new PathGeometry { FillRule = source.FillRule };
        foreach (PathFigure figure in source.Figures)
        {
            var outFigure = new PathFigure(figure.StartPoint, figure.IsClosed)
            {
                IsFilled = figure.IsFilled
            };
            Vector2 current = figure.StartPoint;
            foreach (PathSegment segment in figure.Segments)
            {
                switch (segment)
                {
                    case LineSegment line:
                        outFigure.Segments.Add(new LineSegment(line.Point, line.IsSmoothJoin, line.IsStroked));
                        current = line.Point;
                        break;

                    case QuadraticBezierSegment quad:
                        FlattenQuadratic(current, quad.ControlPoint, quad.Point, tol, quad.IsStroked, outFigure.Segments);
                        current = quad.Point;
                        break;

                    case CubicBezierSegment cubic:
                        FlattenCubic(current, cubic.ControlPoint1, cubic.ControlPoint2, cubic.Point, tol, cubic.IsStroked, outFigure.Segments);
                        current = cubic.Point;
                        break;

                    case RationalQuadraticBezierSegment rQuad:
                        FlattenRationalQuadratic(current, rQuad.ControlPoint, rQuad.Point, rQuad.Weight, tol, rQuad.IsStroked, outFigure.Segments);
                        current = rQuad.Point;
                        break;

                    case RationalCubicBezierSegment rCubic:
                        FlattenRationalCubic(current, rCubic.ControlPoint1, rCubic.ControlPoint2, rCubic.Point, rCubic.Weight1, rCubic.Weight2, tol, rCubic.IsStroked, outFigure.Segments);
                        current = rCubic.Point;
                        break;

                    case ArcSegment arc:
                        FlattenArc(current, arc, tol, outFigure.Segments);
                        current = arc.Point;
                        break;
                }
            }
            result.Figures.Add(outFigure);
        }
        return result;
    }

    /// <summary>
    /// Extracts the normalized arc-length subpath in [<paramref name="trimStart"/>, <paramref name="trimEnd"/>]
    /// from a flattened <see cref="PathGeometry"/> for animated stroke and motion-graphics reveals.
    /// </summary>
    public static PathGeometry TrimPathByArcLength(
        PathGeometry source,
        float trimStart,
        float trimEnd,
        float flatnessTolerance = DefaultFlattenTolerance)
    {
        ArgumentNullException.ThrowIfNull(source);
        float startFrac = Math.Clamp(trimStart, 0f, 1f);
        float endFrac = Math.Clamp(trimEnd, 0f, 1f);
        if (startFrac <= 0f && endFrac >= 1f)
        {
            return source;
        }
        if (endFrac <= startFrac)
        {
            return new PathGeometry { FillRule = source.FillRule };
        }

        PathGeometry flattened = FlattenToLines(source, flatnessTolerance);
        var trimmed = new PathGeometry { FillRule = flattened.FillRule };

        foreach (PathFigure figure in flattened.Figures)
        {
            var points = new List<Vector2>(figure.Segments.Count + 2) { figure.StartPoint };
            foreach (PathSegment seg in figure.Segments)
            {
                if (seg is LineSegment line)
                {
                    points.Add(line.Point);
                }
            }
            if (figure.IsClosed && points.Count > 1 && points[^1] != points[0])
            {
                points.Add(points[0]);
            }
            if (points.Count < 2)
            {
                continue;
            }

            float totalLength = 0f;
            var segLengths = new float[points.Count - 1];
            for (int i = 0; i < segLengths.Length; i++)
            {
                float len = Vector2.Distance(points[i], points[i + 1]);
                segLengths[i] = len;
                totalLength += len;
            }
            if (totalLength <= 1e-6f)
            {
                continue;
            }

            float startDist = startFrac * totalLength;
            float endDist = endFrac * totalLength;
            float accum = 0f;
            PathFigure? outFig = null;

            for (int i = 0; i < segLengths.Length; i++)
            {
                float len = segLengths[i];
                float nextAccum = accum + len;
                if (len <= 1e-6f)
                {
                    continue;
                }

                if (nextAccum >= startDist && accum <= endDist)
                {
                    float t0 = Math.Clamp((startDist - accum) / len, 0f, 1f);
                    float t1 = Math.Clamp((endDist - accum) / len, 0f, 1f);
                    Vector2 p0 = Vector2.Lerp(points[i], points[i + 1], t0);
                    Vector2 p1 = Vector2.Lerp(points[i], points[i + 1], t1);
                    if (outFig is null)
                    {
                        outFig = new PathFigure(p0, isClosed: false)
                        {
                            IsFilled = figure.IsFilled
                        };
                    }
                    outFig.Segments.Add(new LineSegment(p1, isSmoothJoin: false, isStroked: true));
                }
                accum = nextAccum;
                if (accum >= endDist)
                {
                    break;
                }
            }

            if (outFig is not null && outFig.Segments.Count > 0)
            {
                trimmed.Figures.Add(outFig);
            }
        }

        return trimmed;
    }

    private static PathSegment CloneSegment(PathSegment segment) =>
        segment switch
        {
            LineSegment l => new LineSegment(l.Point, l.IsSmoothJoin, l.IsStroked),
            QuadraticBezierSegment q => new QuadraticBezierSegment(q.ControlPoint, q.Point, q.IsSmoothJoin, q.IsStroked),
            CubicBezierSegment c => new CubicBezierSegment(c.ControlPoint1, c.ControlPoint2, c.Point, c.IsSmoothJoin, c.IsStroked),
            RationalQuadraticBezierSegment rq => new RationalQuadraticBezierSegment(rq.ControlPoint, rq.Point, rq.Weight, rq.IsSmoothJoin, rq.IsStroked),
            RationalCubicBezierSegment rc => new RationalCubicBezierSegment(rc.ControlPoint1, rc.ControlPoint2, rc.Point, rc.Weight1, rc.Weight2, rc.IsSmoothJoin, rc.IsStroked),
            ArcSegment a => new ArcSegment(a.Point, a.Size, a.RotationAngle, a.IsLargeArc, a.SweepDirection, a.IsSmoothJoin, a.IsStroked),
            _ => throw new NotSupportedException($"Unsupported PathSegment type '{segment.GetType().Name}'.")
        };

    private static void FlattenQuadratic(
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        float tolerance,
        bool isStroked,
        List<PathSegment> output)
    {
        Vector2 chordMid = 0.5f * (p0 + p2);
        float deviation = Vector2.Distance(p1, chordMid);
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(deviation / MathF.Max(tolerance, 1e-4f)) * 2f), 1, 64);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float inv = 1f - t;
            Vector2 pt = inv * inv * p0 + 2f * inv * t * p1 + t * t * p2;
            output.Add(new LineSegment(pt, isSmoothJoin: i < steps, isStroked: isStroked));
        }
    }

    private static void FlattenCubic(
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        Vector2 p3,
        float tolerance,
        bool isStroked,
        List<PathSegment> output)
    {
        float d1 = Vector2.Distance(p1, Vector2.Lerp(p0, p3, 1f / 3f));
        float d2 = Vector2.Distance(p2, Vector2.Lerp(p0, p3, 2f / 3f));
        float deviation = MathF.Max(d1, d2);
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(deviation / MathF.Max(tolerance, 1e-4f)) * 3f), 1, 96);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float inv = 1f - t;
            Vector2 pt = inv * inv * inv * p0 +
                         3f * inv * inv * t * p1 +
                         3f * inv * t * t * p2 +
                         t * t * t * p3;
            output.Add(new LineSegment(pt, isSmoothJoin: i < steps, isStroked: isStroked));
        }
    }

    private static void FlattenRationalQuadratic(
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        float w1,
        float tolerance,
        bool isStroked,
        List<PathSegment> output)
    {
        float deviation = Vector2.Distance(p1, 0.5f * (p0 + p2));
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(deviation / MathF.Max(tolerance, 1e-4f)) * 3f), 2, 64);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float inv = 1f - t;
            float b0 = inv * inv;
            float b1 = 2f * inv * t * w1;
            float b2 = t * t;
            float denom = MathF.Max(b0 + b1 + b2, 1e-6f);
            Vector2 pt = (b0 * p0 + b1 * p1 + b2 * p2) / denom;
            output.Add(new LineSegment(pt, isSmoothJoin: i < steps, isStroked: isStroked));
        }
    }

    private static void FlattenRationalCubic(
        Vector2 p0,
        Vector2 p1,
        Vector2 p2,
        Vector2 p3,
        float w1,
        float w2,
        float tolerance,
        bool isStroked,
        List<PathSegment> output)
    {
        float d1 = Vector2.Distance(p1, Vector2.Lerp(p0, p3, 1f / 3f));
        float d2 = Vector2.Distance(p2, Vector2.Lerp(p0, p3, 2f / 3f));
        int steps = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(MathF.Max(d1, d2) / MathF.Max(tolerance, 1e-4f)) * 3f), 2, 96);
        for (int i = 1; i <= steps; i++)
        {
            float t = (float)i / steps;
            float inv = 1f - t;
            float b0 = inv * inv * inv;
            float b1 = 3f * inv * inv * t * w1;
            float b2 = 3f * inv * t * t * w2;
            float b3 = t * t * t;
            float denom = MathF.Max(b0 + b1 + b2 + b3, 1e-6f);
            Vector2 pt = (b0 * p0 + b1 * p1 + b2 * p2 + b3 * p3) / denom;
            output.Add(new LineSegment(pt, isSmoothJoin: i < steps, isStroked: isStroked));
        }
    }

    private static void FlattenArc(
        Vector2 start,
        ArcSegment arc,
        float tolerance,
        List<PathSegment> output)
    {
        if (Vector2.DistanceSquared(start, arc.Point) <= 1e-10f ||
            arc.Size.X <= 1e-5f || arc.Size.Y <= 1e-5f)
        {
            output.Add(new LineSegment(arc.Point, arc.IsSmoothJoin, arc.IsStroked));
            return;
        }

        // Convert SVG endpoint parameterization to center parameterization
        float rx = MathF.Abs(arc.Size.X);
        float ry = MathF.Abs(arc.Size.Y);
        float phi = arc.RotationAngle * (MathF.PI / 180f);
        float cosPhi = MathF.Cos(phi);
        float sinPhi = MathF.Sin(phi);

        Vector2 mid = 0.5f * (start - arc.Point);
        float x1p = cosPhi * mid.X + sinPhi * mid.Y;
        float y1p = -sinPhi * mid.X + cosPhi * mid.Y;

        float lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
        if (lambda > 1f)
        {
            float sqrtLambda = MathF.Sqrt(lambda);
            rx *= sqrtLambda;
            ry *= sqrtLambda;
        }

        float num = MathF.Max(0f, rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p);
        float den = MathF.Max(rx * rx * y1p * y1p + ry * ry * x1p * x1p, 1e-9f);
        float sign = (arc.IsLargeArc == (arc.SweepDirection == SweepDirection.Clockwise)) ? -1f : 1f;
        float coef = sign * MathF.Sqrt(num / den);
        float cxp = coef * (rx * y1p / ry);
        float cyp = coef * (-ry * x1p / rx);

        Vector2 center = new Vector2(
            cosPhi * cxp - sinPhi * cyp,
            sinPhi * cxp + cosPhi * cyp) + 0.5f * (start + arc.Point);

        float theta1 = AngleBetween(new Vector2(1f, 0f), new Vector2((x1p - cxp) / rx, (y1p - cyp) / ry));
        float dTheta = AngleBetween(
            new Vector2((x1p - cxp) / rx, (y1p - cyp) / ry),
            new Vector2((-x1p - cxp) / rx, (-y1p - cyp) / ry));

        if (arc.SweepDirection == SweepDirection.Counterclockwise && dTheta > 0f)
        {
            dTheta -= 2f * MathF.PI;
        }
        else if (arc.SweepDirection == SweepDirection.Clockwise && dTheta < 0f)
        {
            dTheta += 2f * MathF.PI;
        }

        float maxRadius = MathF.Max(rx, ry);
        float arcLength = MathF.Abs(dTheta) * maxRadius;
        int steps = Math.Clamp((int)MathF.Ceiling(arcLength / MathF.Max(tolerance * 4f, 0.5f)), 4, 128);
        for (int i = 1; i <= steps; i++)
        {
            float angle = theta1 + dTheta * ((float)i / steps);
            float cosA = MathF.Cos(angle);
            float sinA = MathF.Sin(angle);
            float x = cosPhi * (rx * cosA) - sinPhi * (ry * sinA) + center.X;
            float y = sinPhi * (rx * cosA) + cosPhi * (ry * sinA) + center.Y;
            output.Add(new LineSegment(new Vector2(x, y), isSmoothJoin: i < steps, isStroked: arc.IsStroked));
        }
    }

    private static float AngleBetween(Vector2 u, Vector2 v)
    {
        float dot = Vector2.Dot(u, v);
        float det = u.X * v.Y - u.Y * v.X;
        return MathF.Atan2(det, dot);
    }
}
