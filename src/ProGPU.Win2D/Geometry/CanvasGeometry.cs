using System.Numerics;
using Microsoft.Graphics.Canvas.Text;
using ProGPU.Vector;
using Windows.Foundation;
using Windows.Graphics;

namespace Microsoft.Graphics.Canvas.Geometry;

public enum CanvasGeometryCombine
{
    Union = 0,
    Intersect = 1,
    Xor = 2,
    Exclude = 3
}

public sealed class CanvasGeometry : IGeometrySource2D, IDisposable
{
    private bool _isDisposed;

    internal CanvasGeometry(CanvasDevice device, PathGeometry path)
    {
        Device = device;
        Path = path;
    }

    public CanvasDevice Device { get; }

    internal PathGeometry Path
    {
        get
        {
            ThrowIfDisposed();
            return field;
        }
    }

    public static float DefaultFlatteningTolerance => 0.25f;

    public static CanvasGeometry CreateRectangle(
        ICanvasResourceCreator resourceCreator,
        Rect rectangle) =>
        CreateRectangle(
            resourceCreator,
            (float)rectangle.X,
            (float)rectangle.Y,
            (float)rectangle.Width,
            (float)rectangle.Height);

    public static CanvasGeometry CreateRectangle(
        ICanvasResourceCreator resourceCreator,
        float x,
        float y,
        float width,
        float height)
    {
        CanvasDevice device = GetDevice(resourceCreator);
        ValidateRectangle(x, y, width, height);
        return new CanvasGeometry(
            device,
            PrimitivePathGeometry.CreateRectangle(x, y, width, height));
    }

    public static CanvasGeometry CreateRoundedRectangle(
        ICanvasResourceCreator resourceCreator,
        Rect rectangle,
        float radiusX,
        float radiusY) =>
        CreateRoundedRectangle(
            resourceCreator,
            (float)rectangle.X,
            (float)rectangle.Y,
            (float)rectangle.Width,
            (float)rectangle.Height,
            radiusX,
            radiusY);

    public static CanvasGeometry CreateRoundedRectangle(
        ICanvasResourceCreator resourceCreator,
        float x,
        float y,
        float width,
        float height,
        float radiusX,
        float radiusY)
    {
        CanvasDevice device = GetDevice(resourceCreator);
        ValidateRectangle(x, y, width, height);
        ValidateRadii(radiusX, radiusY);
        return new CanvasGeometry(
            device,
            PrimitivePathGeometry.CreateRoundedRectangle(
                x,
                y,
                width,
                height,
                radiusX,
                radiusY));
    }

    public static CanvasGeometry CreateEllipse(
        ICanvasResourceCreator resourceCreator,
        Vector2 centerPoint,
        float radiusX,
        float radiusY) =>
        CreateEllipse(
            resourceCreator,
            centerPoint.X,
            centerPoint.Y,
            radiusX,
            radiusY);

    public static CanvasGeometry CreateEllipse(
        ICanvasResourceCreator resourceCreator,
        float x,
        float y,
        float radiusX,
        float radiusY)
    {
        CanvasDevice device = GetDevice(resourceCreator);
        ValidateFinite(x, y);
        ValidateRadii(radiusX, radiusY);
        return new CanvasGeometry(
            device,
            PrimitivePathGeometry.CreateEllipse(
                new Vector2(x, y),
                radiusX,
                radiusY));
    }

    public static CanvasGeometry CreateCircle(
        ICanvasResourceCreator resourceCreator,
        Vector2 centerPoint,
        float radius) =>
        CreateEllipse(resourceCreator, centerPoint, radius, radius);

    public static CanvasGeometry CreateCircle(
        ICanvasResourceCreator resourceCreator,
        float x,
        float y,
        float radius) =>
        CreateEllipse(resourceCreator, x, y, radius, radius);

    public static CanvasGeometry CreatePath(CanvasPathBuilder pathBuilder)
    {
        ArgumentNullException.ThrowIfNull(pathBuilder);
        return new CanvasGeometry(
            pathBuilder.Device,
            pathBuilder.CloseAndTakePath());
    }

    public static CanvasGeometry CreatePolygon(
        ICanvasResourceCreator resourceCreator,
        Vector2[] points)
    {
        ArgumentNullException.ThrowIfNull(points);
        CanvasDevice device = GetDevice(resourceCreator);
        var path = new PathGeometry();
        if (points.Length == 0)
        {
            return new CanvasGeometry(device, path);
        }

        ValidateFinite(points[0].X, points[0].Y);
        var figure = new PathFigure(points[0], isClosed: true);
        for (int index = 1; index < points.Length; index++)
        {
            ValidateFinite(points[index].X, points[index].Y);
            figure.Segments.Add(new LineSegment(points[index]));
        }
        path.Figures.Add(figure);
        return new CanvasGeometry(device, path);
    }

    public static CanvasGeometry CreateGroup(
        ICanvasResourceCreator resourceCreator,
        CanvasGeometry[] geometries) =>
        CreateGroup(
            resourceCreator,
            geometries,
            CanvasFilledRegionDetermination.Alternate);

    public static CanvasGeometry CreateGroup(
        ICanvasResourceCreator resourceCreator,
        CanvasGeometry[] geometries,
        CanvasFilledRegionDetermination filledRegionDetermination)
    {
        ArgumentNullException.ThrowIfNull(geometries);
        CanvasDevice device = GetDevice(resourceCreator);
        var path = new PathGeometry
        {
            FillRule = filledRegionDetermination switch
            {
                CanvasFilledRegionDetermination.Alternate => FillRule.EvenOdd,
                CanvasFilledRegionDetermination.Winding => FillRule.Nonzero,
                _ => throw new ArgumentOutOfRangeException(
                    nameof(filledRegionDetermination))
            }
        };
        for (int geometryIndex = 0;
             geometryIndex < geometries.Length;
             geometryIndex++)
        {
            CanvasGeometry geometry = geometries[geometryIndex] ??
                throw new ArgumentException(
                    "Canvas geometry groups cannot contain null entries.",
                    nameof(geometries));
            geometry.ValidateDevice(device);
            PathGeometry addition = ClonePath(geometry.Path);
            for (int figureIndex = 0;
                 figureIndex < addition.Figures.Count;
                 figureIndex++)
            {
                path.Figures.Add(addition.Figures[figureIndex]);
            }
        }
        return new CanvasGeometry(device, path);
    }

    public static CanvasGeometry CreateText(CanvasTextLayout textLayout)
    {
        ArgumentNullException.ThrowIfNull(textLayout);
        return new CanvasGeometry(
            textLayout.Device,
            CanvasGeometryMath.CreateTextPath(textLayout));
    }

    public static CanvasGeometry CreateGlyphRun(
        ICanvasResourceCreator resourceCreator,
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        CanvasTextMeasuringMode measuringMode,
        CanvasGlyphOrientation glyphOrientation)
    {
        CanvasDevice device = GetDevice(resourceCreator);
        ArgumentNullException.ThrowIfNull(fontFace);
        ArgumentNullException.ThrowIfNull(glyphs);
        ValidateFinite(point.X, point.Y);
        if (!float.IsFinite(fontSize) || fontSize <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        }
        _ = isSideways;
        _ = bidiLevel;
        _ = measuringMode;
        _ = glyphOrientation;
        return new CanvasGeometry(
            device,
            CanvasGeometryMath.CreateGlyphRunPath(fontFace, fontSize, point, glyphs));
    }

    public CanvasGeometry CombineWith(
        CanvasGeometry otherGeometry,
        Matrix3x2 otherGeometryTransform,
        CanvasGeometryCombine combine) =>
        CombineWith(
            otherGeometry,
            otherGeometryTransform,
            combine,
            DefaultFlatteningTolerance);

    public CanvasGeometry CombineWith(
        CanvasGeometry otherGeometry,
        Matrix3x2 otherGeometryTransform,
        CanvasGeometryCombine combine,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(otherGeometry);
        otherGeometry.ValidateDevice(Device);
        ValidateMatrix(otherGeometryTransform);
        ValidateFlatteningTolerance(flatteningTolerance);

        int operation = combine switch
        {
            CanvasGeometryCombine.Exclude => 0,
            CanvasGeometryCombine.Intersect => 1,
            CanvasGeometryCombine.Union => 2,
            CanvasGeometryCombine.Xor => 3,
            _ => throw new ArgumentOutOfRangeException(nameof(combine))
        };
        PathGeometry left = Path;
        PathGeometry right = otherGeometryTransform == Matrix3x2.Identity
            ? otherGeometry.Path
            : otherGeometry.Path.CreateTransformed(
                ToMatrix4x4(otherGeometryTransform));
        var combined = new PathGeometry
        {
            IsCombined = true,
            PathA = left,
            PathB = right,
            Op = operation,
            FillRule = left.FillRule == FillRule.EvenOdd ||
                right.FillRule == FillRule.EvenOdd
                ? FillRule.EvenOdd
                : left.FillRule
        };
        return new CanvasGeometry(Device, combined);
    }

    public CanvasGeometry Transform(Matrix3x2 transform)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        return new CanvasGeometry(
            Device,
            Path.CreateTransformed(ToMatrix4x4(transform)));
    }

    public Rect ComputeBounds() => ComputeBounds(Matrix3x2.Identity);

    public Rect ComputeBounds(Matrix3x2 transform)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        return CanvasGeometryMath.ComputeBounds(Path, transform, DefaultFlatteningTolerance);
    }

    public Rect ComputeStrokeBounds(float strokeWidth) =>
        ComputeStrokeBounds(strokeWidth, null, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public Rect ComputeStrokeBounds(float strokeWidth, CanvasStrokeStyle? strokeStyle) =>
        ComputeStrokeBounds(strokeWidth, strokeStyle, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public Rect ComputeStrokeBounds(
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateStrokeWidth(strokeWidth);
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        if (strokeWidth == 0f)
        {
            return ComputeBounds(transform);
        }
        PathGeometry widened = CanvasGeometryMath.Stroke(
            Path,
            strokeWidth,
            strokeStyle,
            transform,
            flatteningTolerance);
        return CanvasGeometryMath.ComputeBounds(widened, Matrix3x2.Identity, flatteningTolerance);
    }

    public float ComputeArea() => ComputeArea(Matrix3x2.Identity, DefaultFlatteningTolerance);

    public float ComputeArea(Matrix3x2 transform, float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.ComputeArea(Path, transform, flatteningTolerance);
    }

    public float ComputePathLength() => ComputePathLength(Matrix3x2.Identity, DefaultFlatteningTolerance);

    public float ComputePathLength(Matrix3x2 transform, float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.ComputePathLength(Path, transform, flatteningTolerance);
    }

    public Vector2 ComputePointOnPath(float distance) =>
        ComputePointOnPath(distance, Matrix3x2.Identity, DefaultFlatteningTolerance, out _);

    public Vector2 ComputePointOnPath(float distance, out Vector2 tangent) =>
        ComputePointOnPath(distance, Matrix3x2.Identity, DefaultFlatteningTolerance, out tangent);

    public Vector2 ComputePointOnPath(
        float distance,
        Matrix3x2 transform,
        float flatteningTolerance,
        out Vector2 tangent)
    {
        ThrowIfDisposed();
        if (!float.IsFinite(distance))
        {
            throw new ArgumentOutOfRangeException(nameof(distance));
        }
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.ComputePointOnPath(
            Path,
            distance,
            transform,
            flatteningTolerance,
            out tangent);
    }

    public bool FillContainsPoint(Vector2 point) =>
        FillContainsPoint(point, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public bool FillContainsPoint(
        Vector2 point,
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateFinite(point.X, point.Y);
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.FillContainsPoint(Path, point, transform, flatteningTolerance);
    }

    public bool StrokeContainsPoint(Vector2 point, float strokeWidth) =>
        StrokeContainsPoint(point, strokeWidth, null, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public bool StrokeContainsPoint(
        Vector2 point,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle) =>
        StrokeContainsPoint(point, strokeWidth, strokeStyle, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public bool StrokeContainsPoint(
        Vector2 point,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateFinite(point.X, point.Y);
        ValidateStrokeWidth(strokeWidth);
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.StrokeContainsPoint(
            Path,
            point,
            strokeWidth,
            strokeStyle,
            transform,
            flatteningTolerance);
    }

    public CanvasGeometryRelation CompareWith(CanvasGeometry otherGeometry) =>
        CompareWith(otherGeometry, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasGeometryRelation CompareWith(
        CanvasGeometry otherGeometry,
        Matrix3x2 otherGeometryTransform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(otherGeometry);
        otherGeometry.ValidateDevice(Device);
        ValidateMatrix(otherGeometryTransform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.CompareWith(
            Path,
            otherGeometry.Path,
            otherGeometryTransform,
            flatteningTolerance);
    }

    public CanvasGeometry Simplify(CanvasGeometrySimplification simplification) =>
        Simplify(simplification, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasGeometry Simplify(
        CanvasGeometrySimplification simplification,
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        if (!Enum.IsDefined(simplification))
        {
            throw new ArgumentOutOfRangeException(nameof(simplification));
        }
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return new CanvasGeometry(
            Device,
            CanvasGeometryMath.Simplify(Path, simplification, transform, flatteningTolerance));
    }

    public CanvasGeometry Outline() => Outline(Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasGeometry Outline(Matrix3x2 transform, float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return new CanvasGeometry(
            Device,
            CanvasGeometryMath.Outline(Path, transform, flatteningTolerance));
    }

    public CanvasGeometry Stroke(float strokeWidth) =>
        Stroke(strokeWidth, null, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasGeometry Stroke(float strokeWidth, CanvasStrokeStyle? strokeStyle) =>
        Stroke(strokeWidth, strokeStyle, Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasGeometry Stroke(
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateStrokeWidth(strokeWidth);
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return new CanvasGeometry(
            Device,
            CanvasGeometryMath.Stroke(Path, strokeWidth, strokeStyle, transform, flatteningTolerance));
    }

    public CanvasTriangleVertices[] Tessellate() =>
        Tessellate(Matrix3x2.Identity, DefaultFlatteningTolerance);

    public CanvasTriangleVertices[] Tessellate(
        Matrix3x2 transform,
        float flatteningTolerance)
    {
        ThrowIfDisposed();
        ValidateMatrix(transform);
        ValidateFlatteningTolerance(flatteningTolerance);
        return CanvasGeometryMath.Tessellate(Path, transform, flatteningTolerance);
    }

    public void SendPathTo(ICanvasPathReceiver pathReceiver)
    {
        ThrowIfDisposed();
        CanvasGeometryMath.SendPathTo(Path, pathReceiver);
    }

    public void Dispose()
    {
        _isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal void ValidateDevice(CanvasDevice requiredDevice)
    {
        ThrowIfDisposed();
        if (!ReferenceEquals(Device, requiredDevice))
        {
            throw new ArgumentException(
                "Canvas geometry resources must belong to the drawing-session device.");
        }
    }

    internal static PathGeometry ClonePath(PathGeometry source)
    {
        PathGeometry resolved = source.IsCombined
            ? CanvasGeometryMath.ResolvePath(source)
            : source;
        var clone = new PathGeometry { FillRule = resolved.FillRule };

        for (int figureIndex = 0; figureIndex < resolved.Figures.Count; figureIndex++)
        {
            PathFigure sourceFigure = resolved.Figures[figureIndex];
            var figure = new PathFigure(sourceFigure.StartPoint, sourceFigure.IsClosed)
            {
                IsFilled = sourceFigure.IsFilled,
                StrokeStartLineCap = sourceFigure.StrokeStartLineCap,
                StrokeEndLineCap = sourceFigure.StrokeEndLineCap
            };
            for (int segmentIndex = 0;
                 segmentIndex < sourceFigure.Segments.Count;
                 segmentIndex++)
            {
                figure.Segments.Add(CloneSegment(
                    sourceFigure.Segments[segmentIndex]));
            }
            clone.Figures.Add(figure);
        }
        return clone;
    }

    private static PathSegment CloneSegment(PathSegment segment) =>
        segment switch
        {
            LineSegment line => new LineSegment(
                line.Point,
                line.IsSmoothJoin,
                line.IsStroked),
            QuadraticBezierSegment quadratic => new QuadraticBezierSegment(
                quadratic.ControlPoint,
                quadratic.Point,
                quadratic.IsSmoothJoin,
                quadratic.IsStroked),
            CubicBezierSegment cubic => new CubicBezierSegment(
                cubic.ControlPoint1,
                cubic.ControlPoint2,
                cubic.Point,
                cubic.IsSmoothJoin,
                cubic.IsStroked),
            ArcSegment arc => new ArcSegment(
                arc.Point,
                arc.Size,
                arc.RotationAngle,
                arc.IsLargeArc,
                arc.SweepDirection,
                arc.IsSmoothJoin,
                arc.IsStroked),
            _ => throw new NotSupportedException(
                $"Path segment type {segment.GetType().Name} is not supported.")
        };

    private static CanvasDevice GetDevice(ICanvasResourceCreator resourceCreator)
    {
        ArgumentNullException.ThrowIfNull(resourceCreator);
        CanvasDevice device = resourceCreator.Device ??
            throw new ArgumentException(
                "The resource creator did not provide a CanvasDevice.",
                nameof(resourceCreator));
        if (device.IsDisposed)
        {
            throw new ObjectDisposedException(nameof(resourceCreator));
        }
        return device;
    }

    private static void ValidateRectangle(
        float x,
        float y,
        float width,
        float height)
    {
        ValidateFinite(x, y);
        ValidateFinite(width, height);
        if (width < 0f || height < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }
    }

    private static void ValidateRadii(float radiusX, float radiusY)
    {
        ValidateFinite(radiusX, radiusY);
        if (radiusX < 0f || radiusY < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(radiusX));
        }
    }

    private static void ValidateStrokeWidth(float strokeWidth)
    {
        if (!float.IsFinite(strokeWidth) || strokeWidth < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(strokeWidth));
        }
    }

    private static void ValidateFlatteningTolerance(float tolerance)
    {
        if (!float.IsFinite(tolerance) || tolerance <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerance));
        }
    }

    private static void ValidateFinite(float first, float second)
    {
        if (!float.IsFinite(first) || !float.IsFinite(second))
        {
            throw new ArgumentOutOfRangeException(nameof(first));
        }
    }

    private static void ValidateMatrix(in Matrix3x2 value)
    {
        if (!CanvasContract.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value));
        }
    }

    private static Matrix4x4 ToMatrix4x4(in Matrix3x2 value) => new(
        value.M11, value.M12, 0f, 0f,
        value.M21, value.M22, 0f, 0f,
        0f, 0f, 1f, 0f,
        value.M31, value.M32, 0f, 1f);

    private void ThrowIfDisposed()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(CanvasGeometry));
        }
    }
}
