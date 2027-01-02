using System.Numerics;

namespace ProGPU.Media.Editing;

/// <summary>
/// Interpolation curve applied between two adjacent keyframes on a timeline track.
/// </summary>
public enum KeyframeInterpolation
{
    Hold = 0,
    Linear = 1,
    EaseIn = 2,
    EaseOut = 3,
    EaseInOut = 4,
    CubicBezier = 5
}

/// <summary>
/// One immutable timed control point on a <see cref="KeyframeTrack{T}"/>.
/// When <see cref="Interpolation"/> is <see cref="KeyframeInterpolation.CubicBezier"/>,
/// <see cref="ControlPoint1"/> and <see cref="ControlPoint2"/> define the unit-square
/// cubic Bézier easing curve with X clamped to [0, 1].
/// </summary>
public readonly record struct Keyframe<T>
    where T : struct
{
    public Keyframe(
        TimeSpan time,
        T value,
        KeyframeInterpolation interpolation = KeyframeInterpolation.Linear,
        Vector2? controlPoint1 = null,
        Vector2? controlPoint2 = null)
    {
        if (time < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(time),
                "Keyframe time cannot be negative.");
        }
        if (!Enum.IsDefined(interpolation))
        {
            throw new ArgumentOutOfRangeException(nameof(interpolation));
        }

        Vector2 cp1 = controlPoint1 ?? new Vector2(0.42f, 0f);
        Vector2 cp2 = controlPoint2 ?? new Vector2(0.58f, 1f);
        if (!float.IsFinite(cp1.X) || !float.IsFinite(cp1.Y) ||
            !float.IsFinite(cp2.X) || !float.IsFinite(cp2.Y) ||
            cp1.X is < 0f or > 1f || cp2.X is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(controlPoint1),
                "Cubic Bézier easing control points must be finite with X in [0, 1].");
        }

        Time = time;
        Value = value;
        Interpolation = interpolation;
        ControlPoint1 = cp1;
        ControlPoint2 = cp2;
    }

    public TimeSpan Time { get; }

    public T Value { get; }

    public KeyframeInterpolation Interpolation { get; }

    public Vector2 ControlPoint1 { get; }

    public Vector2 ControlPoint2 { get; }
}

/// <summary>
/// Deterministic easing evaluation shared across all keyframed timeline tracks.
/// </summary>
public static class KeyframeEasing
{
    public static double Evaluate(
        double progress,
        KeyframeInterpolation interpolation,
        Vector2 controlPoint1,
        Vector2 controlPoint2)
    {
        double u = Math.Clamp(progress, 0d, 1d);
        return interpolation switch
        {
            KeyframeInterpolation.Hold => 0d,
            KeyframeInterpolation.Linear => u,
            KeyframeInterpolation.EaseIn => u * u * u,
            KeyframeInterpolation.EaseOut => 1d - Math.Pow(1d - u, 3d),
            KeyframeInterpolation.EaseInOut => u * u * (3d - 2d * u),
            KeyframeInterpolation.CubicBezier => SolveCubicBezier(
                u,
                controlPoint1.X,
                controlPoint1.Y,
                controlPoint2.X,
                controlPoint2.Y),
            _ => throw new ArgumentOutOfRangeException(nameof(interpolation))
        };
    }

    /// <summary>
    /// Solves the unit-square cubic Bézier curve B(s) = (x(s), y(s)) with
    /// endpoints (0, 0) and (1, 1) for y at the requested x progress using
    /// Newton-Raphson iterations with a guaranteed monotonic bisection fallback.
    /// </summary>
    public static double SolveCubicBezier(
        double x,
        double x1,
        double y1,
        double x2,
        double y2)
    {
        if (x <= 0d)
        {
            return 0d;
        }
        if (x >= 1d)
        {
            return 1d;
        }
        if (Math.Abs(x1 - y1) < 1e-7 && Math.Abs(x2 - y2) < 1e-7)
        {
            return x;
        }

        double ax = 3d * x1 - 3d * x2 + 1d;
        double bx = 3d * x2 - 6d * x1;
        double cx = 3d * x1;

        double ay = 3d * y1 - 3d * y2 + 1d;
        double by = 3d * y2 - 6d * y1;
        double cy = 3d * y1;

        double t = x;
        for (int iteration = 0; iteration < 8; iteration++)
        {
            double xEstimate = ((ax * t + bx) * t + cx) * t - x;
            if (Math.Abs(xEstimate) < 1e-7)
            {
                return ((ay * t + by) * t + cy) * t;
            }
            double derivative = (3d * ax * t + 2d * bx) * t + cx;
            if (Math.Abs(derivative) < 1e-7)
            {
                break;
            }
            double next = t - xEstimate / derivative;
            if (next < 0d || next > 1d)
            {
                break;
            }
            t = next;
        }

        double low = 0d;
        double high = 1d;
        t = x;
        for (int iteration = 0; iteration < 24; iteration++)
        {
            double xEstimate = ((ax * t + bx) * t + cx) * t;
            if (Math.Abs(xEstimate - x) < 1e-7)
            {
                break;
            }
            if (xEstimate < x)
            {
                low = t;
            }
            else
            {
                high = t;
            }
            t = 0.5d * (low + high);
        }

        return ((ay * t + by) * t + cy) * t;
    }
}

/// <summary>
/// Sorted, allocation-free timeline animation track for scalar and vector parameters.
/// Evaluation is O(log K) via binary search with zero per-frame allocations.
/// </summary>
public sealed class KeyframeTrack<T>
    where T : struct
{
    private readonly List<Keyframe<T>> _keyframes = [];

    public KeyframeTrack(T defaultValue)
    {
        ValidateValue(defaultValue);
        DefaultValue = defaultValue;
    }

    public T DefaultValue { get; set; }

    public IReadOnlyList<Keyframe<T>> Keyframes => _keyframes;

    public int Count => _keyframes.Count;

    public bool IsAnimated => _keyframes.Count > 1;

    /// <summary>
    /// Adds or replaces a keyframe at <paramref name="time"/> while keeping
    /// the track sorted strictly by timestamp.
    /// </summary>
    public KeyframeTrack<T> SetKeyframe(
        TimeSpan time,
        T value,
        KeyframeInterpolation interpolation = KeyframeInterpolation.Linear,
        Vector2? controlPoint1 = null,
        Vector2? controlPoint2 = null)
    {
        ValidateValue(value);
        var keyframe = new Keyframe<T>(
            time,
            value,
            interpolation,
            controlPoint1,
            controlPoint2);
        return SetKeyframe(keyframe);
    }

    public KeyframeTrack<T> SetKeyframe(Keyframe<T> keyframe)
    {
        ValidateValue(keyframe.Value);
        int index = BinarySearchTime(keyframe.Time);
        if (index >= 0)
        {
            _keyframes[index] = keyframe;
        }
        else
        {
            _keyframes.Insert(~index, keyframe);
        }
        return this;
    }

    public bool RemoveKeyframe(TimeSpan time)
    {
        int index = BinarySearchTime(time);
        if (index < 0)
        {
            return false;
        }
        _keyframes.RemoveAt(index);
        return true;
    }

    public void Clear() => _keyframes.Clear();

    public KeyframeTrack<T> Clone()
    {
        var clone = new KeyframeTrack<T>(DefaultValue);
        for (int index = 0; index < _keyframes.Count; index++)
        {
            clone._keyframes.Add(_keyframes[index]);
        }
        return clone;
    }

    public T Evaluate(TimeSpan time)
    {
        int count = _keyframes.Count;
        if (count == 0)
        {
            return DefaultValue;
        }
        if (count == 1 || time <= _keyframes[0].Time)
        {
            return _keyframes[0].Value;
        }
        if (time >= _keyframes[count - 1].Time)
        {
            return _keyframes[count - 1].Value;
        }

        int low = 0;
        int high = count - 1;
        while (low + 1 < high)
        {
            int mid = low + ((high - low) >> 1);
            if (_keyframes[mid].Time <= time)
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        Keyframe<T> left = _keyframes[low];
        Keyframe<T> right = _keyframes[high];
        long spanTicks = right.Time.Ticks - left.Time.Ticks;
        if (spanTicks <= 0 || left.Interpolation == KeyframeInterpolation.Hold)
        {
            return left.Value;
        }

        double rawProgress = (double)(time.Ticks - left.Time.Ticks) / spanTicks;
        double eased = KeyframeEasing.Evaluate(
            rawProgress,
            left.Interpolation,
            left.ControlPoint1,
            left.ControlPoint2);
        return Interpolate(left.Value, right.Value, eased);
    }

    private int BinarySearchTime(TimeSpan time)
    {
        int low = 0;
        int high = _keyframes.Count - 1;
        while (low <= high)
        {
            int mid = low + ((high - low) >> 1);
            int cmp = _keyframes[mid].Time.CompareTo(time);
            if (cmp == 0)
            {
                return mid;
            }
            if (cmp < 0)
            {
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }
        return ~low;
    }

    private static T Interpolate(T start, T end, double factor)
    {
        float f = (float)factor;
        if (typeof(T) == typeof(float))
        {
            float a = (float)(object)start;
            float b = (float)(object)end;
            return (T)(object)(a + (b - a) * f);
        }
        if (typeof(T) == typeof(double))
        {
            double a = (double)(object)start;
            double b = (double)(object)end;
            return (T)(object)(a + (b - a) * factor);
        }
        if (typeof(T) == typeof(Vector2))
        {
            Vector2 a = (Vector2)(object)start;
            Vector2 b = (Vector2)(object)end;
            return (T)(object)Vector2.Lerp(a, b, f);
        }
        if (typeof(T) == typeof(Vector3))
        {
            Vector3 a = (Vector3)(object)start;
            Vector3 b = (Vector3)(object)end;
            return (T)(object)Vector3.Lerp(a, b, f);
        }
        if (typeof(T) == typeof(Vector4))
        {
            Vector4 a = (Vector4)(object)start;
            Vector4 b = (Vector4)(object)end;
            return (T)(object)Vector4.Lerp(a, b, f);
        }

        throw new NotSupportedException(
            $"KeyframeTrack interpolation is not supported for type '{typeof(T).Name}'.");
    }

    private static void ValidateValue(T value)
    {
        switch (value)
        {
            case float f when !float.IsFinite(f):
                throw new ArgumentOutOfRangeException(nameof(value), "Keyframe value must be finite.");
            case double d when !double.IsFinite(d):
                throw new ArgumentOutOfRangeException(nameof(value), "Keyframe value must be finite.");
            case Vector2 v2 when !float.IsFinite(v2.X) || !float.IsFinite(v2.Y):
                throw new ArgumentOutOfRangeException(nameof(value), "Keyframe Vector2 value must be finite.");
            case Vector3 v3 when !float.IsFinite(v3.X) || !float.IsFinite(v3.Y) || !float.IsFinite(v3.Z):
                throw new ArgumentOutOfRangeException(nameof(value), "Keyframe Vector3 value must be finite.");
            case Vector4 v4 when !float.IsFinite(v4.X) || !float.IsFinite(v4.Y) || !float.IsFinite(v4.Z) || !float.IsFinite(v4.W):
                throw new ArgumentOutOfRangeException(nameof(value), "Keyframe Vector4 value must be finite.");
            case float or double or Vector2 or Vector3 or Vector4:
                break;
            default:
                throw new NotSupportedException(
                    $"KeyframeTrack supports float, double, Vector2, Vector3, and Vector4; '{typeof(T).Name}' is unsupported.");
        }
    }
}

/// <summary>
/// Selects whether a <see cref="RetimingCurve"/> specifies instantaneous speed
/// multipliers (integrated over timeline time) or direct source timestamps.
/// </summary>
public enum RetimingCurveMode
{
    SpeedRamp = 0,
    DirectTimeRemap = 1
}

/// <summary>
/// Result of evaluating a <see cref="RetimingCurve"/> at one output timeline timestamp.
/// </summary>
public readonly record struct RetimingSample(
    TimeSpan SourceTime,
    long FrameIndexA,
    long FrameIndexB,
    float BlendAlpha,
    double InstantaneousSpeed,
    bool IsReversed);

/// <summary>
/// Maps output timeline time to source media time for constant speed changes,
/// smooth speed ramps, freeze frames, and direct time remapping.
/// </summary>
public sealed class RetimingCurve
{
    public RetimingCurve(
        double constantSpeed = 1d,
        RetimingCurveMode mode = RetimingCurveMode.SpeedRamp)
    {
        if (!double.IsFinite(constantSpeed))
        {
            throw new ArgumentOutOfRangeException(nameof(constantSpeed));
        }
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Mode = mode;
        SpeedTrack = new KeyframeTrack<double>(constantSpeed);
        SourceTimeSecondsTrack = new KeyframeTrack<double>(0d);
    }

    public RetimingCurveMode Mode { get; set; }

    /// <summary>
    /// Initial source time offset added before integrating speed ramps.
    /// </summary>
    public TimeSpan SourceStartOffset { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Instantaneous speed multiplier track used when <see cref="Mode"/> is
    /// <see cref="RetimingCurveMode.SpeedRamp"/> (1.0 = normal, 0.5 = 2x slow-mo,
    /// 2.0 = 2x speed-up, 0.0 = freeze frame, negative = reverse).
    /// </summary>
    public KeyframeTrack<double> SpeedTrack { get; }

    /// <summary>
    /// Explicit source time in seconds mapped from output timeline time when
    /// <see cref="Mode"/> is <see cref="RetimingCurveMode.DirectTimeRemap"/>.
    /// </summary>
    public KeyframeTrack<double> SourceTimeSecondsTrack { get; }

    public RetimingCurve Clone()
    {
        var clone = new RetimingCurve(SpeedTrack.DefaultValue, Mode)
        {
            SourceStartOffset = SourceStartOffset
        };
        clone.SpeedTrack.Clear();
        for (int index = 0; index < SpeedTrack.Count; index++)
        {
            clone.SpeedTrack.SetKeyframe(SpeedTrack.Keyframes[index]);
        }
        clone.SourceTimeSecondsTrack.DefaultValue = SourceTimeSecondsTrack.DefaultValue;
        clone.SourceTimeSecondsTrack.Clear();
        for (int index = 0; index < SourceTimeSecondsTrack.Count; index++)
        {
            clone.SourceTimeSecondsTrack.SetKeyframe(SourceTimeSecondsTrack.Keyframes[index]);
        }
        return clone;
    }

    /// <summary>
    /// Evaluates the source media timestamp corresponding to <paramref name="timelineTime"/>.
    /// For <see cref="RetimingCurveMode.SpeedRamp"/>, integrates the speed track
    /// over [0, timelineTime] using exact piecewise quadrature for linear/hold
    /// spans and 16-point composite Gauss-Legendre / Simpson quadrature for curved easing spans.
    /// </summary>
    public TimeSpan EvaluateSourceTime(
        TimeSpan timelineTime,
        TimeSpan? sourceDurationLimit = null)
    {
        if (timelineTime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timelineTime));
        }

        double seconds;
        if (Mode == RetimingCurveMode.DirectTimeRemap)
        {
            seconds = SourceTimeSecondsTrack.Count == 0
                ? SourceStartOffset.TotalSeconds + timelineTime.TotalSeconds
                : SourceStartOffset.TotalSeconds + SourceTimeSecondsTrack.Evaluate(timelineTime);
        }
        else
        {
            seconds = SourceStartOffset.TotalSeconds + IntegrateSpeedSeconds(timelineTime);
        }

        if (seconds < 0d)
        {
            seconds = 0d;
        }
        if (sourceDurationLimit is { } limit && limit > TimeSpan.Zero)
        {
            double maxSeconds = limit.TotalSeconds;
            if (seconds > maxSeconds)
            {
                seconds = maxSeconds;
            }
        }

        return TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond));
    }

    /// <summary>
    /// Evaluates the instantaneous playback speed multiplier at <paramref name="timelineTime"/>.
    /// </summary>
    public double EvaluateInstantaneousSpeed(TimeSpan timelineTime)
    {
        if (timelineTime < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timelineTime));
        }

        if (Mode == RetimingCurveMode.SpeedRamp)
        {
            return SpeedTrack.Evaluate(timelineTime);
        }

        const double deltaSeconds = 0.001d;
        TimeSpan t0 = timelineTime > TimeSpan.FromSeconds(deltaSeconds)
            ? timelineTime - TimeSpan.FromSeconds(deltaSeconds)
            : TimeSpan.Zero;
        TimeSpan t1 = timelineTime + TimeSpan.FromSeconds(deltaSeconds);
        double dt = (t1 - t0).TotalSeconds;
        if (dt <= 0d)
        {
            return 1d;
        }
        double s0 = SourceTimeSecondsTrack.Evaluate(t0);
        double s1 = SourceTimeSecondsTrack.Evaluate(t1);
        return (s1 - s0) / dt;
    }

    /// <summary>
    /// Evaluates the bracketing source frame pair and fractional interpolation
    /// alpha for GPU optical-flow frame synthesis.
    /// </summary>
    public RetimingSample SampleFrames(
        TimeSpan timelineTime,
        uint sourceFrameRateNumerator,
        uint sourceFrameRateDenominator,
        TimeSpan? sourceDurationLimit = null)
    {
        ArgumentOutOfRangeException.ThrowIfZero(sourceFrameRateNumerator);
        ArgumentOutOfRangeException.ThrowIfZero(sourceFrameRateDenominator);

        TimeSpan sourceTime = EvaluateSourceTime(timelineTime, sourceDurationLimit);
        double speed = EvaluateInstantaneousSpeed(timelineTime);
        double fps = (double)sourceFrameRateNumerator / sourceFrameRateDenominator;
        double exactFrame = sourceTime.TotalSeconds * fps;
        if (!double.IsFinite(exactFrame) || exactFrame < 0d)
        {
            exactFrame = 0d;
        }

        long maxFrame = long.MaxValue - 1;
        if (sourceDurationLimit is { } limit && limit > TimeSpan.Zero)
        {
            maxFrame = Math.Max(0L, (long)Math.Floor(limit.TotalSeconds * fps));
        }

        long frameA = Math.Min((long)Math.Floor(exactFrame), maxFrame);
        long frameB = Math.Min(frameA + 1L, maxFrame);
        float alpha = frameA == frameB
            ? 0f
            : (float)Math.Clamp(exactFrame - frameA, 0d, 1d);
        return new RetimingSample(
            sourceTime,
            frameA,
            frameB,
            alpha,
            speed,
            speed < 0d);
    }

    private double IntegrateSpeedSeconds(TimeSpan endTime)
    {
        double targetSeconds = endTime.TotalSeconds;
        if (targetSeconds <= 0d)
        {
            return 0d;
        }

        IReadOnlyList<Keyframe<double>> keys = SpeedTrack.Keyframes;
        if (keys.Count == 0)
        {
            return SpeedTrack.DefaultValue * targetSeconds;
        }
        if (keys.Count == 1)
        {
            return keys[0].Value * targetSeconds;
        }

        double total = 0d;
        double cursor = 0d;

        // Constant leading span before the first keyframe
        double firstKeySec = keys[0].Time.TotalSeconds;
        if (firstKeySec > 0d)
        {
            double segEnd = Math.Min(targetSeconds, firstKeySec);
            total += keys[0].Value * (segEnd - cursor);
            cursor = segEnd;
            if (cursor >= targetSeconds)
            {
                return total;
            }
        }

        // Piecewise integration across each keyframe interval
        for (int index = 0; index < keys.Count - 1 && cursor < targetSeconds; index++)
        {
            Keyframe<double> k0 = keys[index];
            Keyframe<double> k1 = keys[index + 1];
            double t0 = k0.Time.TotalSeconds;
            double t1 = k1.Time.TotalSeconds;
            if (t1 <= cursor)
            {
                continue;
            }

            double segStart = Math.Max(cursor, t0);
            double segEnd = Math.Min(targetSeconds, t1);
            double segDuration = segEnd - segStart;
            if (segDuration <= 0d)
            {
                continue;
            }

            if (k0.Interpolation == KeyframeInterpolation.Hold)
            {
                total += k0.Value * segDuration;
            }
            else if (k0.Interpolation == KeyframeInterpolation.Linear)
            {
                double span = t1 - t0;
                double vStart = k0.Value + (k1.Value - k0.Value) * ((segStart - t0) / span);
                double vEnd = k0.Value + (k1.Value - k0.Value) * ((segEnd - t0) / span);
                total += 0.5d * (vStart + vEnd) * segDuration;
            }
            else
            {
                // Composite Simpson's rule over 16 subintervals (exact for cubics, high precision for Bezier)
                const int steps = 16;
                double h = segDuration / steps;
                double span = t1 - t0;
                double sum = EvalInterval(k0, k1, (segStart - t0) / span) +
                             EvalInterval(k0, k1, (segEnd - t0) / span);
                for (int step = 1; step < steps; step++)
                {
                    double sampleTime = segStart + step * h;
                    double weight = (step & 1) == 1 ? 4d : 2d;
                    sum += weight * EvalInterval(k0, k1, (sampleTime - t0) / span);
                }
                total += sum * (h / 3d);
            }

            cursor = segEnd;
        }

        // Constant trailing span after the final keyframe
        if (cursor < targetSeconds)
        {
            total += keys[^1].Value * (targetSeconds - cursor);
        }

        return total;
    }

    private static double EvalInterval(
        Keyframe<double> k0,
        Keyframe<double> k1,
        double progress)
    {
        double eased = KeyframeEasing.Evaluate(
            progress,
            k0.Interpolation,
            k0.ControlPoint1,
            k0.ControlPoint2);
        return k0.Value + (k1.Value - k0.Value) * eased;
    }
}
